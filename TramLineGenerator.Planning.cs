using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Routes;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoTramLines
{
    public partial class TramLineGenerator
    {
        private class StopCandidateSlot
        {
            public string SlotId;
            public int LaneStateId;
            public int EdgeIndex;
            public Entity EdgeEntity;
            public Entity HubEntity;
            public float3 Position;
            public float3 Forward;
            public string Name;
            public string PlacementKind; // "Median", "Curbside", "Station"
            public bool IsExisting;
            public Entity ExistingStopEntity;
            public bool IsTwowayTerminus;
            public float EdgeT;
            public bool TargetEdgeForward;
            public bool Covered;
        }

        private void ExecuteCalculatePlan(Entity districtEntity, bool incrementVariant)
        {
            ScopedDistrictEntity = districtEntity;
            if (incrementVariant)
                PlanVariantCounter++;
            else
                PlanVariantCounter = 1;

            PlannedRoutes.Clear();

            var health = _assigner.AnalyzeNow();
            health.ExistingLineCount = CountExistingTramLines();
            LatestDiagnostics = health;

            if (!FindTramStopPrefabs(out _, out _))
            {
                PlanStatus = "idle";
                ProgressText = ModLocalization.Translate("AutoTramLines.Status.ErrNoStopPrefab", "Error: No valid tram stop prefabs found.");
                PlanRevision++;
                return;
            }

            if (!health.CanPlan)
            {
                PlanStatus = "idle";
                ProgressText = health.PrimaryWarning;
                ProgressPercent = 0f;
                PlanRevision++;
                return;
            }

            // 1. Collect pre-existing stops (both trackside & station bays) and map onto valid DirectedLaneStates
            var existingAnchors = CollectExistingStopAnchors();
            var slotsByStateId = new Dictionary<int, List<StopCandidateSlot>>();
            var allSlots = new List<StopCandidateSlot>();

            GenerateStopSlotsForValidNetwork(districtEntity, existingAnchors, allSlots, slotsByStateId);

            int minStops = math.max(2, Mod.setting != null ? Mod.setting.MinStopsPerLine : 4);
            int maxStops = math.max(minStops, Mod.setting != null ? Mod.setting.MaxStopsPerLine : 22);
            float maxLength = math.max(800f, Mod.setting != null ? Mod.setting.MaxRouteLength : 15000f);
            bool allowTwowayTermini = Mod.setting == null || Mod.setting.AllowTwowayShuttleTermini;
            bool connectHubs = Mod.setting != null && Mod.setting.ConnectTransitHubs;

            if (allSlots.Count < 2)
            {
                PlanStatus = "idle";
                string scopeName = GetDistrictDisplayName(districtEntity);
                ProgressText = districtEntity != Entity.Null
                    ? ModLocalization.Format("AutoTramLines.Status.DistrictTooFewStops", "District '{0}' has only {1} valid tram stop slots (minimum {2} required).", scopeName, allSlots.Count, minStops)
                    : ModLocalization.Format("AutoTramLines.Status.CityTooFewStops", "Only {0} valid tram stop locations could be resolved (minimum {1} required).", allSlots.Count, minStops);
                PlanRevision++;
                return;
            }

            // Mark stops already actively served by existing tram lines so incremental district planning skips already-served ones when possible
            var activeExistingStopEntities = GetStopsAlreadyOnActiveTramLines();
            int uncoveredCount = 0;
            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (sl.IsExisting && activeExistingStopEntities.Contains(sl.ExistingStopEntity))
                {
                    sl.Covered = true;
                }
                else
                {
                    uncoveredCount++;
                }
            }

            if (uncoveredCount == 0 && allSlots.Count >= 2)
            {
                // Still allow regenerating proposals if user explicitly calculates a plan on an existing network
                for (int i = 0; i < allSlots.Count; i++)
                    allSlots[i].Covered = false;
            }

            int nextRouteNum = GetNextAvailableLineNumber();
            int variantSeed = PlanVariantCounter - 1;
            var routes = new List<PlannedRoute>();

            // 2. Optional Express Hub-to-Hub Connectors (when multiple tram/intermodal hubs share a reachable island)
            var slotsById = new Dictionary<string, StopCandidateSlot>(allSlots.Count);
            for (int i = 0; i < allSlots.Count; i++)
                slotsById[allSlots[i].SlotId] = allSlots[i];

            if (connectHubs)
            {
                BuildHubExpressRoutes(allSlots, slotsByStateId, slotsById, routes, ref nextRouteNum, minStops, maxStops, maxLength, allowTwowayTermini);
            }

            // 3. Plan main corridor loops and two-way shuttle lines covering uncovered tram track slots
            BuildCorridorTramRoutes(allSlots, slotsByStateId, slotsById, routes, ref nextRouteNum, minStops, maxStops, maxLength, allowTwowayTermini, variantSeed);

            if (routes.Count == 0)
            {
                PlanStatus = "idle";
                ProgressText = ModLocalization.Translate("AutoTramLines.Status.NoValidLoops",
                    "No valid tram routes could be formed: add turning loops or two-way single-track termini on dead ends.");
                ProgressPercent = 0f;
                PlanRevision++;
                return;
            }

            PlannedRoutes.AddRange(routes);
            UpdatePlanColors(Mod.setting != null ? Mod.setting.LineColoring : Setting.LineColorMode.PerStation);

            int totalStopsPlanned = 0;
            for (int i = 0; i < PlannedRoutes.Count; i++)
                totalStopsPlanned += PlannedRoutes[i].Stops.Count;

            PlanStatus = "ready";
            ProgressPercent = 1f;
            if (health.DisconnectedIslandCount > 0 || health.DeadEndStubCount > 0)
            {
                ProgressText = ModLocalization.Format("AutoTramLines.Status.PreviewReadyWarn",
                    "Preview Ready: {0} tram lines ({1} stops) · {2} disconnected area(s), {3} dead-end stub(s).",
                    PlannedRoutes.Count, totalStopsPlanned, health.DisconnectedIslandCount, health.DeadEndStubCount);
            }
            else
            {
                ProgressText = ModLocalization.Format("AutoTramLines.Status.PreviewReady",
                    "Preview Ready: {0} tram lines proposed ({1} stops).", PlannedRoutes.Count, totalStopsPlanned);
            }

            PlanRevision++;
            log.Info($"Tram plan ready: {PlannedRoutes.Count} route(s), {totalStopsPlanned} stop assignment(s), {health.DisconnectedIslandCount} disconnected island(s), {health.DeadEndStubCount} stub(s).");
        }

        private HashSet<Entity> GetStopsAlreadyOnActiveTramLines()
        {
            var served = new HashSet<Entity>();
            using var routes = _existingTramRouteQuery.ToEntityArray(Allocator.Temp);
            for (int r = 0; r < routes.Length; r++)
            {
                Entity routeEnt = routes[r];
                if (!IsTramRouteEntity(routeEnt) || !EntityManager.HasBuffer<RouteWaypoint>(routeEnt))
                    continue;

                var wps = EntityManager.GetBuffer<RouteWaypoint>(routeEnt);
                for (int w = 0; w < wps.Length; w++)
                {
                    Entity wp = wps[w].m_Waypoint;
                    if (wp != Entity.Null && EntityManager.HasComponent<Connected>(wp))
                    {
                        Entity st = EntityManager.GetComponentData<Connected>(wp).m_Connected;
                        if (st != Entity.Null)
                            served.Add(st);
                    }
                }
            }
            return served;
        }

        private struct ExistingStopAnchor
        {
            public Entity StopEntity;
            public Entity AttachedEdge;
            public Entity RouteLaneEntity;
            public float3 Position;
            public float3 Forward;
            public bool IsStationBay;
            public Entity OwnerHub;
            public string Name;
        }

        private List<ExistingStopAnchor> CollectExistingStopAnchors()
        {
            var anchors = new List<ExistingStopAnchor>();
            using var stops = _existingTramStopQuery.ToEntityArray(Allocator.Temp);

            for (int i = 0; i < stops.Length; i++)
            {
                Entity stopEnt = stops[i];
                if (!EntityManager.HasComponent<Game.Objects.Transform>(stopEnt))
                    continue;

                var tform = EntityManager.GetComponentData<Game.Objects.Transform>(stopEnt);
                Entity attachedEdge = Entity.Null;
                if (EntityManager.HasComponent<Attached>(stopEnt))
                    attachedEdge = EntityManager.GetComponentData<Attached>(stopEnt).m_Parent;

                Entity routeLane = Entity.Null;
                if (EntityManager.HasComponent<RouteLane>(stopEnt))
                    routeLane = EntityManager.GetComponentData<RouteLane>(stopEnt).m_StartLane;

                bool isStation = false;
                Entity ownerHub = Entity.Null;
                if (EntityManager.HasComponent<Game.Common.Owner>(stopEnt))
                {
                    isStation = true;
                    ownerHub = EntityManager.GetComponentData<Game.Common.Owner>(stopEnt).m_Owner;
                }

                anchors.Add(new ExistingStopAnchor
                {
                    StopEntity = stopEnt,
                    AttachedEdge = attachedEdge,
                    RouteLaneEntity = routeLane,
                    Position = tform.m_Position,
                    Forward = math.mul(tform.m_Rotation, new float3(0f, 0f, 1f)),
                    IsStationBay = isStation,
                    OwnerHub = ownerHub,
                    Name = GetEntityLabel(stopEnt, ModLocalization.Translate("AutoTramLines.Status.StationBay", "Station Platform"))
                });
            }

            return anchors;
        }

        private struct PlacedGraphStop
        {
            public Entity EdgeEntity;
            public int EdgeIndex;
            public float DistFromStart;
            public float DistFromEnd;
            public float3 Position;
            public float2 FwdXZ;
            public bool IsExisting;
        }

        private struct GeneratedCorridorStop
        {
            public TramEdgeRecord EdgeRec;
            public float EdgeT;
            public bool TargetEdgeForward;
            public bool IsTwowayTerminus;
            public float3 Position;
            public float3 Forward;
            public string PlacementKind;
        }

        private struct CorridorSegment
        {
            public TramEdgeRecord EdgeRec;
            public bool ForwardInCorridor;
            public float CumStart;
            public float CumEnd;
        }

        private class StopCorridor
        {
            public List<CorridorSegment> Segments = new List<CorridorSegment>();
            public float TotalLength;
            public Entity StartNode;
            public Entity EndNode;
            public bool StartDeadEnd;
            public bool EndDeadEnd;
        }

        private static void AddSlotToStateMap(Dictionary<int, List<StopCandidateSlot>> slotsByStateId, int stateId, StopCandidateSlot slot, bool stateForwardAlongEdge)
        {
            if (stateId < 0)
                return;

            if (!slotsByStateId.TryGetValue(stateId, out var list))
            {
                list = new List<StopCandidateSlot>(2);
                slotsByStateId[stateId] = list;
            }
            list.Add(slot);
            if (list.Count > 1)
            {
                list.Sort((a, b) => stateForwardAlongEdge ? a.EdgeT.CompareTo(b.EdgeT) : b.EdgeT.CompareTo(a.EdgeT));
            }
        }

        private void GenerateStopSlotsForValidNetwork(
            Entity districtFilter,
            List<ExistingStopAnchor> existingAnchors,
            List<StopCandidateSlot> allSlots,
            Dictionary<int, List<StopCandidateSlot>> slotsByStateId)
        {
            float targetSpacing = math.max(60f, Mod.setting != null ? Mod.setting.TargetStopSpacing : 280f);

            // 1. Register pre-existing station bays and existing trackside stops onto exact matching valid DirectedLaneStates
            for (int a = 0; a < existingAnchors.Count; a++)
            {
                var anc = existingAnchors[a];
                if (districtFilter != Entity.Null && !IsPointInDistrict(districtFilter, anc.Position) &&
                    !(anc.AttachedEdge != Entity.Null && IsEdgeInDistrict(anc.AttachedEdge, districtFilter)))
                {
                    continue;
                }

                int matchedStateId = MatchAnchorToValidLaneState(anc);
                if (matchedStateId < 0)
                    continue;

                var state = _scanner.LaneStates[matchedStateId];
                _assigner.EdgeToNearestHub.TryGetValue(state.EdgeEntity, out Entity hubEnt);

                float edgeT = 0.5f;
                if (state.EdgeEntity != Entity.Null && EntityManager.HasComponent<Curve>(state.EdgeEntity))
                {
                    var curve = EntityManager.GetComponentData<Curve>(state.EdgeEntity);
                    MathUtils.Distance(curve.m_Bezier.xz, anc.Position.xz, out edgeT);
                    edgeT = math.clamp(edgeT, 0f, 1f);
                }

                var slot = new StopCandidateSlot
                {
                    SlotId = $"exist_{anc.StopEntity.Index}",
                    LaneStateId = matchedStateId,
                    EdgeIndex = state.EdgeIndex,
                    EdgeEntity = state.EdgeEntity,
                    HubEntity = anc.OwnerHub != Entity.Null ? anc.OwnerHub : hubEnt,
                    Position = anc.Position,
                    Forward = math.normalizesafe(state.ExitPos - state.EntryPos, new float3(0f, 0f, 1f)),
                    Name = anc.Name,
                    PlacementKind = anc.IsStationBay ? "Station" : "Existing",
                    IsExisting = true,
                    ExistingStopEntity = anc.StopEntity,
                    IsTwowayTerminus = state.IsTwoway && state.OppositeTwowayStateId >= 0,
                    EdgeT = edgeT,
                    TargetEdgeForward = state.IsForwardAlongEdge
                };

                AddSlotToStateMap(slotsByStateId, matchedStateId, slot, state.IsForwardAlongEdge);
                allSlots.Add(slot);
            }

            // 2. Collect all eligible edges with at least one valid round-trip stop-candidate lane
            var eligibleEdgeIndices = new HashSet<int>();
            var validStateByEdgeDir = new Dictionary<(int edgeIdx, bool fwd), int>();
            for (int s = 0; s < _scanner.LaneStates.Count; s++)
            {
                if (!_assigner.StateValidRoundTrip[s])
                    continue;
                var st = _scanner.LaneStates[s];
                if (!st.IsStopCandidateEdge || st.IsBuildingOwned || st.IsRestrictedTrack)
                    continue;
                if (!IsEdgeInDistrict(st.EdgeEntity, districtFilter))
                    continue;

                var rec = _scanner.TramEdges[st.EdgeIndex];
                if (rec.IsTunnelOrBlocked)
                    continue;

                eligibleEdgeIndices.Add(st.EdgeIndex);
                if (!st.IsReverseOnTwoway && !validStateByEdgeDir.ContainsKey((st.EdgeIndex, st.IsForwardAlongEdge)))
                    validStateByEdgeDir[(st.EdgeIndex, st.IsForwardAlongEdge)] = s;
            }

            var generated = GenerateUniformCorridorStops(
                eligibleEdgeIndices,
                existingAnchors,
                targetSpacing,
                (edgeRec, goFwd) =>
                {
                    if (edgeRec.HasTwowayLane)
                        return validStateByEdgeDir.ContainsKey((edgeRec.EdgeIndex, true)) || validStateByEdgeDir.ContainsKey((edgeRec.EdgeIndex, false));
                    return validStateByEdgeDir.ContainsKey((edgeRec.EdgeIndex, goFwd));
                });

            string fallbackTrack = ModLocalization.Translate("AutoTramLines.Status.TrackFallback", "Tram Track");
            string stopPrefix = ModLocalization.Translate("AutoTramLines.Status.NewStopPrefix", "New Tram Stop");

            for (int i = 0; i < generated.Count; i++)
            {
                var gen = generated[i];
                var rec = gen.EdgeRec;

                int primaryStateId = -1;
                if (rec.HasTwowayLane)
                {
                    if (!validStateByEdgeDir.TryGetValue((rec.EdgeIndex, true), out primaryStateId))
                        validStateByEdgeDir.TryGetValue((rec.EdgeIndex, false), out primaryStateId);
                }
                else
                {
                    validStateByEdgeDir.TryGetValue((rec.EdgeIndex, gen.TargetEdgeForward), out primaryStateId);
                }

                if (primaryStateId < 0)
                    continue;

                _assigner.EdgeToNearestHub.TryGetValue(rec.EdgeEntity, out Entity hubEnt);
                string street = GetTrackStreetName(rec.EdgeEntity) ?? fallbackTrack;
                int subIdx = i;

                var slot = new StopCandidateSlot
                {
                    SlotId = $"new_{rec.EdgeEntity.Index}_{primaryStateId}_{subIdx}",
                    LaneStateId = primaryStateId,
                    EdgeIndex = rec.EdgeIndex,
                    EdgeEntity = rec.EdgeEntity,
                    HubEntity = hubEnt,
                    Position = gen.Position,
                    Forward = gen.Forward,
                    Name = $"{stopPrefix} {street}",
                    PlacementKind = gen.PlacementKind,
                    IsExisting = false,
                    ExistingStopEntity = Entity.Null,
                    IsTwowayTerminus = gen.IsTwowayTerminus,
                    EdgeT = gen.EdgeT,
                    TargetEdgeForward = gen.TargetEdgeForward
                };

                allSlots.Add(slot);

                // Register slot on all matching directional lane states on this edge (including opposite twoway state)
                for (int l = 0; l < rec.TrackLanes.Count; l++)
                {
                    var lane = rec.TrackLanes[l];
                    if (lane.IsRestrictedTrack)
                        continue;

                    if (rec.HasTwowayLane)
                    {
                        if (lane.ForwardStateId >= 0 && _assigner.StateValidRoundTrip[lane.ForwardStateId])
                            AddSlotToStateMap(slotsByStateId, lane.ForwardStateId, slot, _scanner.LaneStates[lane.ForwardStateId].IsForwardAlongEdge);
                        if (lane.ReverseTwowayStateId >= 0 && _assigner.StateValidRoundTrip[lane.ReverseTwowayStateId])
                            AddSlotToStateMap(slotsByStateId, lane.ReverseTwowayStateId, slot, _scanner.LaneStates[lane.ReverseTwowayStateId].IsForwardAlongEdge);
                    }
                    else if (lane.TraversesEdgeForward == gen.TargetEdgeForward && lane.ForwardStateId >= 0 && _assigner.StateValidRoundTrip[lane.ForwardStateId])
                    {
                        AddSlotToStateMap(slotsByStateId, lane.ForwardStateId, slot, gen.TargetEdgeForward);
                    }
                }
            }
        }

        private void SeedExistingStopsIntoGraphIndex(
            List<ExistingStopAnchor> existingAnchors,
            Dictionary<Entity, List<PlacedGraphStop>> stopsByEdge,
            List<PlacedGraphStop> allPlacedStops)
        {
            if (existingAnchors == null)
                return;

            for (int a = 0; a < existingAnchors.Count; a++)
            {
                var anc = existingAnchors[a];
                TramEdgeRecord ancEdge = null;
                if (anc.AttachedEdge != Entity.Null)
                    _scanner.EdgeLookup.TryGetValue(anc.AttachedEdge, out ancEdge);

                // Resolve travel direction along track rather than stop's sideways ToTrack shelter orientation
                float2 fwdXZ = math.normalizesafe(anc.Forward.xz, new float2(0f, 1f));
                if (anc.RouteLaneEntity != Entity.Null)
                {
                    for (int s = 0; s < _scanner.LaneStates.Count; s++)
                    {
                        var st = _scanner.LaneStates[s];
                        if (st.LaneEntity == anc.RouteLaneEntity && !st.IsReverseOnTwoway)
                        {
                            fwdXZ = math.normalizesafe((st.ExitPos - st.EntryPos).xz, fwdXZ);
                            if (ancEdge == null)
                                ancEdge = _scanner.TramEdges[st.EdgeIndex];
                            break;
                        }
                    }
                }
                else if (ancEdge != null)
                {
                    fwdXZ = ResolveClosestTrackTangentXZ(ancEdge, anc.Position);
                }

                float distStart = 0f;
                float distEnd = 0f;
                int edgeIdx = -1;
                Entity edgeEnt = Entity.Null;
                if (ancEdge != null)
                {
                    edgeIdx = ancEdge.EdgeIndex;
                    edgeEnt = ancEdge.EdgeEntity;
                    float edgeT = 0.5f;
                    if (EntityManager.HasComponent<Curve>(edgeEnt))
                    {
                        var curve = EntityManager.GetComponentData<Curve>(edgeEnt);
                        MathUtils.Distance(curve.m_Bezier.xz, anc.Position.xz, out edgeT);
                        edgeT = math.clamp(edgeT, 0f, 1f);
                    }
                    distStart = edgeT * ancEdge.Length;
                    distEnd = math.max(0f, ancEdge.Length - distStart);
                }

                var placed = new PlacedGraphStop
                {
                    EdgeEntity = edgeEnt,
                    EdgeIndex = edgeIdx,
                    DistFromStart = distStart,
                    DistFromEnd = distEnd,
                    Position = anc.Position,
                    FwdXZ = fwdXZ,
                    IsExisting = true
                };

                allPlacedStops.Add(placed);
                if (edgeEnt != Entity.Null)
                {
                    if (!stopsByEdge.TryGetValue(edgeEnt, out var list))
                    {
                        list = new List<PlacedGraphStop>(2);
                        stopsByEdge[edgeEnt] = list;
                    }
                    list.Add(placed);
                }
            }
        }

        private float2 ResolveClosestTrackTangentXZ(TramEdgeRecord edge, float3 pos)
        {
            float bestDistSq = float.MaxValue;
            float2 bestDir = math.normalizesafe(edge.TangentMid.xz, new float2(0f, 1f));
            for (int i = 0; i < edge.TrackLanes.Count; i++)
            {
                var lane = edge.TrackLanes[i];
                float dSq = math.distancesq(lane.MidPos.xz, pos.xz);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestDir = math.normalizesafe((lane.EndPos - lane.StartPos).xz, bestDir);
                }
            }
            return bestDir;
        }

        private List<GeneratedCorridorStop> GenerateUniformCorridorStops(
            HashSet<int> eligibleEdgeIndices,
            List<ExistingStopAnchor> existingAnchors,
            float targetSpacing,
            Func<TramEdgeRecord, bool, bool> isDirectionAllowed)
        {
            var results = new List<GeneratedCorridorStop>();
            if (eligibleEdgeIndices == null || eligibleEdgeIndices.Count == 0)
                return results;

            var stopsByEdge = new Dictionary<Entity, List<PlacedGraphStop>>();
            var allPlacedStops = new List<PlacedGraphStop>();
            SeedExistingStopsIntoGraphIndex(existingAnchors, stopsByEdge, allPlacedStops);

            float minSameDirGraphDist = math.clamp(targetSpacing * 0.58f, 45f, 450f);
            float minCornerClearance = 20f;
            float existingClearance = math.min(55f, minSameDirGraphDist * 0.6f);

            var corridors = BuildStopCorridors(eligibleEdgeIndices);

            for (int c = 0; c < corridors.Count; c++)
            {
                var corridor = corridors[c];
                bool hasDeadEnd = corridor.StartDeadEnd || corridor.EndDeadEnd;
                if (corridor.TotalLength < 16f && !hasDeadEnd)
                    continue;

                int stationCount = math.max(1, (int)math.floor(corridor.TotalLength / targetSpacing + 0.5f));
                for (int k = 0; k < stationCount; k++)
                {
                    float targetDist;
                    if (stationCount == 1 && (corridor.StartDeadEnd ^ corridor.EndDeadEnd) && corridor.TotalLength >= 36f)
                        targetDist = corridor.EndDeadEnd ? corridor.TotalLength * 0.65f : corridor.TotalLength * 0.35f;
                    else
                        targetDist = (k + 0.5f) * (corridor.TotalLength / stationCount);

                    if (!TryPickSegmentAtCorridorDist(corridor, targetDist, targetSpacing, out var seg, out float edgeT))
                        continue;

                    var rec = seg.EdgeRec;
                    bool isTerm = IsEdgeDeadEndTerminus(rec);
                    float minT = math.min(0.45f, 12f / math.max(24f, rec.Length));
                    float maxT = 1f - minT;
                    edgeT = math.clamp(edgeT, minT, maxT);

                    if (rec.HasTwowayLane)
                    {
                        bool goFwd = isDirectionAllowed == null || isDirectionAllowed(rec, true) || !isDirectionAllowed(rec, false);
                        if (isDirectionAllowed != null && !isDirectionAllowed(rec, goFwd))
                            continue;

                        TryAcceptCorridorStopCandidate(
                            rec, edgeT, goFwd, isTerm, targetSpacing, minSameDirGraphDist, minCornerClearance, existingClearance,
                            stopsByEdge, allPlacedStops, results);
                        continue;
                    }

                    bool wantFwd = rec.HasForwardLane && (isDirectionAllowed == null || isDirectionAllowed(rec, true));
                    bool wantBwd = rec.HasBackwardLane && (isDirectionAllowed == null || isDirectionAllowed(rec, false));

                    if (wantFwd && wantBwd)
                    {
                        float tFwd = edgeT;
                        float tBwd = edgeT;

                        if (TryResolveStopAreaAndTrackMetrics(rec, true, edgeT, out var pFwd) &&
                            TryResolveStopAreaAndTrackMetrics(rec, false, edgeT, out var pBwd) &&
                            (pFwd.HasOpposingTrackAcrossMedian || pBwd.HasOpposingTrackAcrossMedian) &&
                            math.distancesq(pFwd.Position.xz, pBwd.Position.xz) < 3.0f * 3.0f &&
                            rec.Length >= 36f)
                        {
                            // Stagger slightly along narrow shared central medians so opposing shelters do not overlap
                            float deltaT = math.min(0.18f, 3.5f / rec.Length);
                            tFwd = math.clamp(edgeT + deltaT, minT, maxT);
                            tBwd = math.clamp(edgeT - deltaT, minT, maxT);
                        }

                        TryAcceptCorridorStopCandidate(
                            rec, tFwd, true, false, targetSpacing, minSameDirGraphDist, minCornerClearance, existingClearance,
                            stopsByEdge, allPlacedStops, results);
                        TryAcceptCorridorStopCandidate(
                            rec, tBwd, false, false, targetSpacing, minSameDirGraphDist, minCornerClearance, existingClearance,
                            stopsByEdge, allPlacedStops, results);
                    }
                    else if (wantFwd)
                    {
                        TryAcceptCorridorStopCandidate(
                            rec, edgeT, true, false, targetSpacing, minSameDirGraphDist, minCornerClearance, existingClearance,
                            stopsByEdge, allPlacedStops, results);
                    }
                    else if (wantBwd)
                    {
                        TryAcceptCorridorStopCandidate(
                            rec, edgeT, false, false, targetSpacing, minSameDirGraphDist, minCornerClearance, existingClearance,
                            stopsByEdge, allPlacedStops, results);
                    }
                }
            }

            return results;
        }

        private void TryAcceptCorridorStopCandidate(
            TramEdgeRecord rec,
            float edgeT,
            bool goFwd,
            bool isTerm,
            float targetSpacing,
            float minSameDirGraphDist,
            float minCornerClearance,
            float existingClearance,
            Dictionary<Entity, List<PlacedGraphStop>> stopsByEdge,
            List<PlacedGraphStop> allPlacedStops,
            List<GeneratedCorridorStop> results)
        {
            if (!ComputeStopPoseOnEdge(rec, goFwd, edgeT, out float3 stopPos, out float3 stopFwd, out string placementKind, out _))
                return;

            if (HasConflictingNonTramStopNearPosition(rec.EdgeEntity, stopPos, placementKind == "Median"))
            {
                float minT = math.min(0.45f, 12f / math.max(24f, rec.Length));
                float maxT = 1f - minT;
                if (!TryFindNonConflictingShiftedStopMetrics(rec, goFwd, edgeT, minT, maxT, out float shiftedT, out var altPlacement))
                    return;

                edgeT = shiftedT;
                stopPos = altPlacement.Position;
                stopFwd = altPlacement.StopForward;
                placementKind = altPlacement.PlacementKind;
            }

            float reqSameDir = isTerm ? math.min(50f, minSameDirGraphDist * 0.6f) : minSameDirGraphDist;
            float2 cFwdXZ = math.normalizesafe(stopFwd.xz, new float2(0f, 1f));
            float distStart = edgeT * rec.Length;
            float distEnd = math.max(0f, rec.Length - distStart);

            if (IsStopTooCloseAlongTrackGraph(rec, distStart, distEnd, stopPos, cFwdXZ, reqSameDir, minCornerClearance, existingClearance, stopsByEdge, allPlacedStops))
                return;

            var placed = new PlacedGraphStop
            {
                EdgeEntity = rec.EdgeEntity,
                EdgeIndex = rec.EdgeIndex,
                DistFromStart = distStart,
                DistFromEnd = distEnd,
                Position = stopPos,
                FwdXZ = cFwdXZ,
                IsExisting = false
            };

            allPlacedStops.Add(placed);
            if (!stopsByEdge.TryGetValue(rec.EdgeEntity, out var edgeStops))
            {
                edgeStops = new List<PlacedGraphStop>(2);
                stopsByEdge[rec.EdgeEntity] = edgeStops;
            }
            edgeStops.Add(placed);

            results.Add(new GeneratedCorridorStop
            {
                EdgeRec = rec,
                EdgeT = edgeT,
                TargetEdgeForward = goFwd,
                IsTwowayTerminus = isTerm,
                Position = stopPos,
                Forward = stopFwd,
                PlacementKind = placementKind
            });
        }

        private bool IsStopTooCloseAlongTrackGraph(
            TramEdgeRecord rec,
            float candDistFromStart,
            float candDistFromEnd,
            float3 candPos,
            float2 candFwdXZ,
            float minSameDirGraphDist,
            float minCornerClearance,
            float existingClearance,
            Dictionary<Entity, List<PlacedGraphStop>> stopsByEdge,
            List<PlacedGraphStop> allPlacedStops)
        {
            // 1. Prevent physical crowding / shelter collisions at tight corners and exact duplicates
            float cornerSq = minCornerClearance * minCornerClearance;
            float existingSq = 18f * 18f;
            for (int i = 0; i < allPlacedStops.Count; i++)
            {
                var ex = allPlacedStops[i];
                float dSq = math.distancesq(candPos.xz, ex.Position.xz);
                if (ex.EdgeIndex == rec.EdgeIndex && math.dot(candFwdXZ, ex.FwdXZ) < -0.35f)
                    continue; // Paired opposite direction across the same road

                if (ex.IsExisting && dSq < existingSq)
                    return true;
                if (dSq < cornerSq && math.dot(candFwdXZ, ex.FwdXZ) > -0.35f)
                    return true;
            }

            // 2. Same-edge intra-edge spacing check (same travel direction or nearby existing stop)
            if (stopsByEdge.TryGetValue(rec.EdgeEntity, out var sameEdgeStops))
            {
                for (int i = 0; i < sameEdgeStops.Count; i++)
                {
                    var ex = sameEdgeStops[i];
                    float delta = math.abs(candDistFromStart - ex.DistFromStart);
                    float dot = math.dot(candFwdXZ, ex.FwdXZ);
                    if (dot > 0.35f && delta < minSameDirGraphDist)
                        return true;
                    if (ex.IsExisting && dot > -0.35f && delta < existingClearance)
                        return true;
                }
            }

            // 3. Bounded Dijkstra along connected tram edges so parallel streets never block each other across empty space
            var bestNodeDist = new Dictionary<Entity, float>(16);
            var queue = new List<(Entity node, float dist)>(16);

            if (rec.StartNode != Entity.Null && candDistFromStart < minSameDirGraphDist)
            {
                bestNodeDist[rec.StartNode] = candDistFromStart;
                queue.Add((rec.StartNode, candDistFromStart));
            }
            if (rec.EndNode != Entity.Null && candDistFromEnd < minSameDirGraphDist)
            {
                if (!bestNodeDist.TryGetValue(rec.EndNode, out float prev) || candDistFromEnd < prev)
                {
                    bestNodeDist[rec.EndNode] = candDistFromEnd;
                    queue.Add((rec.EndNode, candDistFromEnd));
                }
            }

            var expanded = new HashSet<Entity>();
            while (queue.Count > 0)
            {
                int bestIdx = 0;
                for (int i = 1; i < queue.Count; i++)
                {
                    if (queue[i].dist < queue[bestIdx].dist)
                        bestIdx = i;
                }
                var cur = queue[bestIdx];
                queue.RemoveAt(bestIdx);

                if (!expanded.Add(cur.node))
                    continue;

                if (!_scanner.NodeToEdges.TryGetValue(cur.node, out var adjEdges))
                    continue;

                for (int i = 0; i < adjEdges.Count; i++)
                {
                    var adj = adjEdges[i];
                    if (adj.EdgeIndex == rec.EdgeIndex)
                        continue;

                    if (stopsByEdge.TryGetValue(adj.EdgeEntity, out var adjStops))
                    {
                        for (int s = 0; s < adjStops.Count; s++)
                        {
                            var st = adjStops[s];
                            float edgeStep = adj.StartNode == cur.node ? st.DistFromStart : st.DistFromEnd;
                            float totalDist = cur.dist + edgeStep;
                            float dot = math.dot(candFwdXZ, st.FwdXZ);

                            if (dot > 0.35f && totalDist < minSameDirGraphDist)
                                return true;
                            if (st.IsExisting && totalDist < existingClearance && dot > -0.35f)
                                return true;
                        }
                    }

                    Entity nextNode = adj.StartNode == cur.node ? adj.EndNode : adj.StartNode;
                    if (nextNode == Entity.Null || expanded.Contains(nextNode))
                        continue;

                    float nextDist = cur.dist + adj.Length;
                    if (nextDist < minSameDirGraphDist &&
                        (!bestNodeDist.TryGetValue(nextNode, out float prevBest) || nextDist < prevBest))
                    {
                        bestNodeDist[nextNode] = nextDist;
                        queue.Add((nextNode, nextDist));
                    }
                }
            }

            return false;
        }

        private List<StopCorridor> BuildStopCorridors(HashSet<int> eligibleEdgeIndices)
        {
            var sortedSeeds = new List<TramEdgeRecord>(eligibleEdgeIndices.Count);
            foreach (int idx in eligibleEdgeIndices)
                sortedSeeds.Add(_scanner.TramEdges[idx]);

            sortedSeeds.Sort((a, b) =>
            {
                int cmp = b.Length.CompareTo(a.Length);
                return cmp != 0 ? cmp : a.EdgeIndex.CompareTo(b.EdgeIndex);
            });

            var usedEdges = new HashSet<int>();
            var corridors = new List<StopCorridor>();

            for (int i = 0; i < sortedSeeds.Count; i++)
            {
                var seed = sortedSeeds[i];
                if (!usedEdges.Add(seed.EdgeIndex))
                    continue;

                var forwardChain = new List<(TramEdgeRecord edge, bool fwd)>();
                Entity tailNode = seed.EndNode;
                TramEdgeRecord curEdge = seed;
                bool curFwd = true;

                while (tailNode != Entity.Null &&
                       TryPickCorridorContinuation(curEdge, curFwd, tailNode, eligibleEdgeIndices, usedEdges, out var nextEdge, out bool nextFwd))
                {
                    usedEdges.Add(nextEdge.EdgeIndex);
                    forwardChain.Add((nextEdge, nextFwd));
                    tailNode = nextFwd ? nextEdge.EndNode : nextEdge.StartNode;
                    curEdge = nextEdge;
                    curFwd = nextFwd;
                }

                var backwardChain = new List<(TramEdgeRecord edge, bool fwd)>();
                Entity headNode = seed.StartNode;
                curEdge = seed;
                curFwd = false; // Walking backwards out of seed.StartNode

                while (headNode != Entity.Null &&
                       TryPickCorridorContinuation(curEdge, curFwd, headNode, eligibleEdgeIndices, usedEdges, out var prevEdge, out bool walkOutFwd))
                {
                    usedEdges.Add(prevEdge.EdgeIndex);
                    // Oriented along corridor direction (into headNode -> toward seed)
                    bool orientedFwd = !walkOutFwd;
                    backwardChain.Add((prevEdge, orientedFwd));
                    headNode = walkOutFwd ? prevEdge.EndNode : prevEdge.StartNode;
                    curEdge = prevEdge;
                    curFwd = walkOutFwd;
                }

                var corridor = new StopCorridor();
                float cum = 0f;
                for (int b = backwardChain.Count - 1; b >= 0; b--)
                {
                    var item = backwardChain[b];
                    corridor.Segments.Add(new CorridorSegment
                    {
                        EdgeRec = item.edge,
                        ForwardInCorridor = item.fwd,
                        CumStart = cum,
                        CumEnd = cum + item.edge.Length
                    });
                    cum += item.edge.Length;
                }

                corridor.Segments.Add(new CorridorSegment
                {
                    EdgeRec = seed,
                    ForwardInCorridor = true,
                    CumStart = cum,
                    CumEnd = cum + seed.Length
                });
                cum += seed.Length;

                for (int f = 0; f < forwardChain.Count; f++)
                {
                    var item = forwardChain[f];
                    corridor.Segments.Add(new CorridorSegment
                    {
                        EdgeRec = item.edge,
                        ForwardInCorridor = item.fwd,
                        CumStart = cum,
                        CumEnd = cum + item.edge.Length
                    });
                    cum += item.edge.Length;
                }

                corridor.TotalLength = cum;
                var firstSeg = corridor.Segments[0];
                var lastSeg = corridor.Segments[corridor.Segments.Count - 1];
                corridor.StartNode = firstSeg.ForwardInCorridor ? firstSeg.EdgeRec.StartNode : firstSeg.EdgeRec.EndNode;
                corridor.EndNode = lastSeg.ForwardInCorridor ? lastSeg.EdgeRec.EndNode : lastSeg.EdgeRec.StartNode;
                corridor.StartDeadEnd = corridor.StartNode != Entity.Null &&
                    (!_scanner.NodeToEdges.TryGetValue(corridor.StartNode, out var startAdj) || startAdj.Count <= 1);
                corridor.EndDeadEnd = corridor.EndNode != Entity.Null &&
                    (!_scanner.NodeToEdges.TryGetValue(corridor.EndNode, out var endAdj) || endAdj.Count <= 1);

                corridors.Add(corridor);
            }

            corridors.Sort((a, b) =>
            {
                int cmp = b.TotalLength.CompareTo(a.TotalLength);
                return cmp != 0 ? cmp : a.Segments[0].EdgeRec.EdgeIndex.CompareTo(b.Segments[0].EdgeRec.EdgeIndex);
            });

            return corridors;
        }

        private bool TryPickCorridorContinuation(
            TramEdgeRecord curEdge,
            bool curTraversedFwd,
            Entity viaNode,
            HashSet<int> eligibleEdgeIndices,
            HashSet<int> usedEdges,
            out TramEdgeRecord nextEdge,
            out bool nextTraversedFwd)
        {
            nextEdge = null;
            nextTraversedFwd = true;

            if (!_scanner.NodeToEdges.TryGetValue(viaNode, out var incident) || incident.Count < 2)
                return false;

            float2 arriveDirXZ = GetEdgeDirectionAtNodeXZ(curEdge, viaNode, leavingNode: false);
            int deg = incident.Count;
            float minDot = deg <= 2 ? 0.30f : 0.78f;

            float bestDot = minDot;
            TramEdgeRecord bestCand = null;
            bool bestFwd = true;

            for (int i = 0; i < incident.Count; i++)
            {
                var cand = incident[i];
                if (cand.EdgeIndex == curEdge.EdgeIndex || usedEdges.Contains(cand.EdgeIndex) || !eligibleEdgeIndices.Contains(cand.EdgeIndex))
                    continue;
                if (cand.HasTwowayLane != curEdge.HasTwowayLane)
                    continue;

                float2 leaveDirXZ = GetEdgeDirectionAtNodeXZ(cand, viaNode, leavingNode: true);
                float dot = math.dot(arriveDirXZ, leaveDirXZ);
                if (dot > bestDot)
                {
                    bestDot = dot;
                    bestCand = cand;
                    bestFwd = cand.StartNode == viaNode;
                }
            }

            if (bestCand == null)
                return false;

            // At 3+ way junctions require mutual straight-through pairing so stitching is intersection-order independent
            if (deg >= 3)
            {
                float2 revArrive = GetEdgeDirectionAtNodeXZ(bestCand, viaNode, leavingNode: false);
                int mutualBestIdx = curEdge.EdgeIndex;
                float mutualBestDot = float.MinValue;
                for (int i = 0; i < incident.Count; i++)
                {
                    var other = incident[i];
                    if (other.EdgeIndex == bestCand.EdgeIndex)
                        continue;
                    float d = math.dot(revArrive, GetEdgeDirectionAtNodeXZ(other, viaNode, leavingNode: true));
                    if (d > mutualBestDot)
                    {
                        mutualBestDot = d;
                        mutualBestIdx = other.EdgeIndex;
                    }
                }
                if (mutualBestIdx != curEdge.EdgeIndex)
                    return false;
            }

            nextEdge = bestCand;
            nextTraversedFwd = bestFwd;
            return true;
        }

        private float2 GetEdgeDirectionAtNodeXZ(TramEdgeRecord edge, Entity node, bool leavingNode)
        {
            float2 dirAtStart = math.normalizesafe(edge.TangentMid.xz, new float2(0f, 1f));
            float2 dirAtEnd = dirAtStart;
            if (edge.EdgeEntity != Entity.Null && EntityManager.HasComponent<Curve>(edge.EdgeEntity))
            {
                var curve = EntityManager.GetComponentData<Curve>(edge.EdgeEntity);
                dirAtStart = math.normalizesafe(MathUtils.Tangent(curve.m_Bezier, 0f).xz, dirAtStart);
                dirAtEnd = math.normalizesafe(MathUtils.Tangent(curve.m_Bezier, 1f).xz, dirAtStart);
            }

            if (edge.StartNode == node)
                return leavingNode ? dirAtStart : -dirAtStart;
            return leavingNode ? -dirAtEnd : dirAtEnd;
        }

        private static bool TryPickSegmentAtCorridorDist(
            StopCorridor corridor,
            float targetDist,
            float targetSpacing,
            out CorridorSegment chosenSeg,
            out float edgeT)
        {
            chosenSeg = default;
            edgeT = 0.5f;
            if (corridor.Segments.Count == 0)
                return false;

            int exactIdx = corridor.Segments.Count - 1;
            for (int i = 0; i < corridor.Segments.Count; i++)
            {
                if (targetDist <= corridor.Segments[i].CumEnd || i == corridor.Segments.Count - 1)
                {
                    exactIdx = i;
                    break;
                }
            }

            // Avoid dropping a shelter onto a tiny <20m intersection connector if a nearby real street block exists
            if (corridor.Segments[exactIdx].EdgeRec.Length < 20f)
            {
                int bestAlt = -1;
                float bestOffset = float.MaxValue;
                float maxShift = targetSpacing * 0.45f;
                for (int i = 0; i < corridor.Segments.Count; i++)
                {
                    var s = corridor.Segments[i];
                    if (s.EdgeRec.Length < 20f)
                        continue;

                    float clampedDist = math.clamp(targetDist, s.CumStart + 10f, s.CumEnd - 10f);
                    float offset = math.abs(clampedDist - targetDist);
                    if (offset < bestOffset && offset <= maxShift)
                    {
                        bestOffset = offset;
                        bestAlt = i;
                    }
                }
                if (bestAlt >= 0)
                    exactIdx = bestAlt;
            }

            chosenSeg = corridor.Segments[exactIdx];
            float len = math.max(1f, chosenSeg.EdgeRec.Length);
            float localDist = math.clamp(targetDist - chosenSeg.CumStart, 0f, len);
            float tAlongCorridor = localDist / len;
            edgeT = chosenSeg.ForwardInCorridor ? tAlongCorridor : (1f - tAlongCorridor);
            return true;
        }

        private bool IsEdgeDeadEndTerminus(TramEdgeRecord rec)
        {
            int startDeg = _scanner.NodeToEdges.TryGetValue(rec.StartNode, out var sl) ? sl.Count : 0;
            int endDeg = _scanner.NodeToEdges.TryGetValue(rec.EndNode, out var el) ? el.Count : 0;
            return startDeg <= 1 || endDeg <= 1;
        }

        private int MatchAnchorToValidLaneState(ExistingStopAnchor anc)
        {
            int bestState = -1;
            float bestScore = float.MaxValue;

            for (int i = 0; i < _scanner.LaneStates.Count; i++)
            {
                if (!_assigner.StateValidRoundTrip[i])
                    continue;

                var st = _scanner.LaneStates[i];
                if (anc.RouteLaneEntity != Entity.Null && st.LaneEntity == anc.RouteLaneEntity && !st.IsReverseOnTwoway)
                    return i;

                float distSq = math.distancesq(st.MidPos.xz, anc.Position.xz);
                if (anc.AttachedEdge != Entity.Null && st.EdgeEntity == anc.AttachedEdge)
                {
                    distSq *= 0.25f;
                }
                else if (distSq > 55f * 55f)
                {
                    continue;
                }

                if (distSq < bestScore)
                {
                    bestScore = distSq;
                    bestState = i;
                }
            }

            return bestState;
        }

        private void BuildHubExpressRoutes(
            List<StopCandidateSlot> allSlots,
            Dictionary<int, List<StopCandidateSlot>> slotsByStateId,
            Dictionary<string, StopCandidateSlot> slotsById,
            List<PlannedRoute> routes,
            ref int nextRouteNum,
            int minStops,
            int maxStops,
            float maxLength,
            bool allowTwoway)
        {
            var hubList = new List<TramHubInfo>();
            hubList.AddRange(_depotFinder.TramStations);
            hubList.AddRange(_depotFinder.TramDepots);
            if (hubList.Count < 2)
                return;

            var hubAnchorStates = new Dictionary<Entity, int>();
            for (int h = 0; h < hubList.Count; h++)
            {
                var hub = hubList[h];
                int bestSt = PickBestValidHubState(hub);
                if (bestSt >= 0)
                    hubAnchorStates[hub.HubEntity] = bestSt;
            }

            var paired = new HashSet<string>();
            for (int i = 0; i < hubList.Count; i++)
            {
                var hubA = hubList[i];
                if (!hubAnchorStates.TryGetValue(hubA.HubEntity, out int stA))
                    continue;

                // Connect to nearest other hub on the same island
                Entity bestHubB = Entity.Null;
                int bestStB = -1;
                float bestDistSq = float.MaxValue;

                for (int j = i + 1; j < hubList.Count; j++)
                {
                    var hubB = hubList[j];
                    if (hubA.IslandId != hubB.IslandId || !hubAnchorStates.TryGetValue(hubB.HubEntity, out int stB))
                        continue;

                    string pairKey = hubA.HubEntity.Index < hubB.HubEntity.Index
                        ? $"{hubA.HubEntity.Index}_{hubB.HubEntity.Index}"
                        : $"{hubB.HubEntity.Index}_{hubA.HubEntity.Index}";
                    if (paired.Contains(pairKey))
                        continue;

                    float dSq = math.distancesq(hubA.Position.xz, hubB.Position.xz);
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestHubB = hubB.HubEntity;
                        bestStB = stB;
                    }
                }

                if (bestHubB == Entity.Null || bestStB < 0)
                    continue;

                if (!TryFindShortestDirectedPath(stA, bestStB, null, maxLength * 0.55f, allowTwoway, out var leg1, out float len1))
                    continue;

                var avoidSet = new HashSet<int>();
                for (int k = 1; k + 1 < leg1.Count; k++)
                {
                    if (!_scanner.LaneStates[leg1[k]].IsTwoway)
                        avoidSet.Add(leg1[k]);
                }

                if (!TryFindShortestDirectedPath(bestStB, stA, avoidSet, maxLength * 0.55f, allowTwoway, out var leg2, out float len2))
                    continue;

                var combined = CombineCycleStates(leg1, leg2);
                float totalLen = len1 + len2;
                if (totalLen > maxLength)
                    continue;

                var route = BuildPlannedRouteFromStateCycle(
                    combined, totalLen, slotsByStateId, hubA.HubEntity, "HubShuttle", nextRouteNum, minStops, maxStops);

                if (route != null)
                {
                    routes.Add(route);
                    nextRouteNum++;
                    MarkPlannedRouteSlotsCovered(route, slotsById);
                    paired.Add(hubA.HubEntity.Index < bestHubB.Index
                        ? $"{hubA.HubEntity.Index}_{bestHubB.Index}"
                        : $"{bestHubB.Index}_{hubA.HubEntity.Index}");
                }
            }
        }

        private void BuildCorridorTramRoutes(
            List<StopCandidateSlot> allSlots,
            Dictionary<int, List<StopCandidateSlot>> slotsByStateId,
            Dictionary<string, StopCandidateSlot> slotsById,
            List<PlannedRoute> routes,
            ref int nextRouteNum,
            int minStops,
            int maxStops,
            float maxLength,
            bool allowTwoway,
            int variantSeed)
        {
            const int MaxLinesPerPlan = 48;

            while (routes.Count < MaxLinesPerPlan)
            {
                // Find highest priority uncovered slot on a reachable depot island
                StopCandidateSlot seedSlot = PickNextSeedSlot(allSlots, variantSeed);
                if (seedSlot == null)
                    break;

                int originState = PickOriginAnchorForSlot(seedSlot);
                if (originState < 0)
                    originState = seedSlot.LaneStateId;

                // Walk outbound greedily along uncovered tracks favoring straight continuation and uncovered stops,
                // OR towards seedSlot and onward into a turning loop / two-way terminus.
                if (!TryBuildClosedCorridorCircuit(
                        originState,
                        seedSlot.LaneStateId,
                        slotsByStateId,
                        maxStops,
                        maxLength,
                        allowTwoway,
                        variantSeed,
                        out var cycleStates,
                        out float totalLen,
                        out bool usedTwowayReversal))
                {
                    seedSlot.Covered = true;
                    continue;
                }

                Entity hubEnt = ResolveHubForCycle(cycleStates, seedSlot.HubEntity);
                string lineType = usedTwowayReversal ? "Pendulum" : "Loop";

                var planned = BuildPlannedRouteFromStateCycle(
                    cycleStates, totalLen, slotsByStateId, hubEnt, lineType, nextRouteNum, minStops, maxStops);

                if (planned == null)
                {
                    seedSlot.Covered = true;
                    continue;
                }

                routes.Add(planned);
                nextRouteNum++;
                MarkPlannedRouteSlotsCovered(planned, slotsById);
                seedSlot.Covered = true;
            }
        }

        private StopCandidateSlot PickNextSeedSlot(List<StopCandidateSlot> allSlots, int variantSeed)
        {
            StopCandidateSlot best = null;
            float bestScore = float.MinValue;

            for (int i = 0; i < allSlots.Count; i++)
            {
                var sl = allSlots[i];
                if (sl.Covered)
                    continue;

                float distToHub = _assigner.EdgeDistanceToHub.TryGetValue(sl.EdgeEntity, out float d) ? d : 500f;
                // Furth-first uncovered seed produces natural radial lines out to outer loops/termini
                float score = distToHub * 1.15f + (sl.IsTwowayTerminus ? 600f : 0f) + (sl.IsExisting ? 120f : 0f);
                if (variantSeed > 0)
                {
                    uint hash = (uint)(sl.LaneStateId * 2654435761u ^ (uint)(variantSeed * 2246822519u));
                    score += (hash % 350);
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = sl;
                }
            }

            return best;
        }

        private int PickOriginAnchorForSlot(StopCandidateSlot seedSlot)
        {
            int seedIsland = _scanner.TramEdges[seedSlot.EdgeIndex].IslandId;

            if (seedSlot.HubEntity != Entity.Null && _depotFinder.HubLookup.TryGetValue(seedSlot.HubEntity, out var hub) &&
                hub.IslandId == seedIsland)
            {
                int hubState = PickBestValidHubState(hub);
                if (hubState >= 0)
                    return hubState;
            }

            // Pick closest tram station on the same island if available
            float bestDistSq = float.MaxValue;
            int bestAnchor = -1;
            for (int s = 0; s < _depotFinder.TramStations.Count; s++)
            {
                var st = _depotFinder.TramStations[s];
                if (st.IslandId != seedIsland)
                    continue;
                int stState = PickBestValidHubState(st);
                if (stState < 0)
                    continue;
                float dSq = math.distancesq(st.Position.xz, seedSlot.Position.xz);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestAnchor = stState;
                }
            }

            if (bestAnchor >= 0)
                return bestAnchor;

            return seedSlot.LaneStateId;
        }

        private int PickBestValidHubState(TramHubInfo hub)
        {
            for (int s = 0; s < hub.SeedLaneStates.Count; s++)
            {
                int stId = hub.SeedLaneStates[s];
                if (stId >= 0 && stId < _assigner.StateValidRoundTrip.Length && _assigner.StateValidRoundTrip[stId])
                {
                    // Prefer stop-candidate edges near the hub rather than interior building yard dead tracks or restricted tracks
                    var st = _scanner.LaneStates[stId];
                    if (!st.IsBuildingOwned && !st.IsRestrictedTrack)
                        return stId;
                }
            }
            for (int s = 0; s < hub.SeedLaneStates.Count; s++)
            {
                int stId = hub.SeedLaneStates[s];
                if (stId >= 0 && stId < _assigner.StateValidRoundTrip.Length && _assigner.StateValidRoundTrip[stId])
                {
                    if (!_scanner.LaneStates[stId].IsRestrictedTrack)
                        return stId;
                }
            }
            for (int s = 0; s < hub.SeedLaneStates.Count; s++)
            {
                int stId = hub.SeedLaneStates[s];
                if (stId >= 0 && stId < _assigner.StateValidRoundTrip.Length && _assigner.StateValidRoundTrip[stId])
                    return stId;
            }
            return -1;
        }

        private bool TryBuildClosedCorridorCircuit(
            int originState,
            int targetSeedState,
            Dictionary<int, List<StopCandidateSlot>> slotsByStateId,
            int maxStops,
            float maxLength,
            bool allowTwoway,
            int variantSeed,
            out List<int> fullCycle,
            out float totalLength,
            out bool usedTwowayReversal)
        {
            fullCycle = null;
            totalLength = 0f;
            usedTwowayReversal = false;

            float halfBudget = maxLength * 0.48f;
            var outboundStates = new List<int>(64);
            var visitedInOutbound = new HashSet<int>();

            // Leg 1a: Route from originState -> targetSeedState (if different)
            float curLen = 0f;
            if (originState != targetSeedState)
            {
                if (!TryFindShortestDirectedPath(originState, targetSeedState, null, halfBudget, allowTwoway, out var legToTarget, out float distToTarget))
                {
                    // Fallback: treat targetSeedState itself as loop origin
                    originState = targetSeedState;
                    outboundStates.Add(originState);
                    visitedInOutbound.Add(originState);
                }
                else
                {
                    for (int k = 0; k < legToTarget.Count; k++)
                    {
                        outboundStates.Add(legToTarget[k]);
                        visitedInOutbound.Add(legToTarget[k]);
                    }
                    curLen = distToTarget;
                }
            }
            else
            {
                outboundStates.Add(originState);
                visitedInOutbound.Add(originState);
            }

            // Leg 1b: Extend forward greedily along uncovered tracks up to turn/loop limit
            int curState = outboundStates[outboundStates.Count - 1];
            int curStopCount = CountUniqueSlotsInList(outboundStates, slotsByStateId);
            int maxOutboundStops = math.max(2, (maxStops + 1) / 2);

            for (int step = 0; step < 80; step++)
            {
                if (curStopCount >= maxOutboundStops || curLen >= halfBudget)
                    break;

                var stateObj = _scanner.LaneStates[curState];
                float3 curDir = math.normalizesafe(stateObj.ExitPos - stateObj.EntryPos, new float3(0f, 0f, 1f));

                int bestNext = -1;
                float bestScore = float.MinValue;
                bool bestIsRev = false;
                float bestStepCost = 0f;

                for (int o = 0; o < stateObj.Outgoing.Count; o++)
                {
                    var trans = stateObj.Outgoing[o];
                    int nxt = trans.TargetStateId;
                    if (nxt < 0 || !_assigner.StateValidRoundTrip[nxt])
                        continue;

                    if (trans.IsReversalAtTerminus && !allowTwoway)
                        continue;

                    if (visitedInOutbound.Contains(nxt))
                        continue;

                    var nxtObj = _scanner.LaneStates[nxt];
                    if (nxtObj.IsRestrictedTrack)
                        continue;
                    float stepLen = nxtObj.Length + trans.TransitionCost;
                    if (curLen + stepLen > halfBudget)
                        continue;

                    float3 nxtDir = math.normalizesafe(nxtObj.ExitPos - nxtObj.EntryPos, new float3(0f, 0f, 1f));
                    float alignment = math.dot(curDir.xz, nxtDir.xz);

                    float score = alignment * 45f;
                    if (slotsByStateId.TryGetValue(nxt, out var slList) && slList.Count > 0)
                    {
                        bool hasUncovered = false;
                        for (int k = 0; k < slList.Count; k++)
                        {
                            if (!slList[k].Covered)
                            {
                                hasUncovered = true;
                                break;
                            }
                        }
                        score += hasUncovered ? 85f : 8f;
                    }
                    if (!trans.IsReversalAtTerminus && IsOppositeEdgeLanePresent(nxt, visitedInOutbound))
                    {
                        // Small bonus for taking forward track when opposite lane already tracked
                        score -= 5f;
                    }
                    if (trans.IsReversalAtTerminus)
                    {
                        // Reversing at a Twoway terminus turns into inbound leg
                        score = (step == 0 || !HasNonReversalValidOut(stateObj, visitedInOutbound)) ? 20f : -25f;
                    }
                    if (variantSeed > 0)
                    {
                        score += (((uint)(nxt * 48271 ^ variantSeed * 16807)) % 18);
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestNext = nxt;
                        bestIsRev = trans.IsReversalAtTerminus;
                        bestStepCost = stepLen;
                    }
                }

                if (bestNext < 0)
                    break;

                outboundStates.Add(bestNext);
                visitedInOutbound.Add(bestNext);
                curLen += bestStepCost;
                curState = bestNext;
                curStopCount = CountUniqueSlotsInList(outboundStates, slotsByStateId);

                if (bestIsRev)
                {
                    usedTwowayReversal = true;
                    break;
                }
            }

            // Leg 2: Close cycle from curState -> originState via shortest legal directed path
            var penalizeRepeat = new HashSet<int>();
            for (int k = 1; k + 1 < outboundStates.Count; k++)
            {
                if (!_scanner.LaneStates[outboundStates[k]].IsTwoway)
                    penalizeRepeat.Add(outboundStates[k]);
            }

            if (!TryFindShortestDirectedPath(curState, originState, penalizeRepeat, maxLength - curLen + 400f, allowTwoway, out var returnStates, out float retLen))
            {
                return false;
            }

            fullCycle = CombineCycleStates(outboundStates, returnStates);
            totalLength = curLen + retLen;

            // Detect whether any transition inside fullCycle uses a Twoway terminus reversal
            for (int i = 0; i + 1 < fullCycle.Count; i++)
            {
                int u = fullCycle[i];
                int v = fullCycle[i + 1];
                if (_scanner.LaneStates[u].OppositeTwowayStateId == v)
                {
                    usedTwowayReversal = true;
                    break;
                }
            }

            return fullCycle.Count >= 2;
        }

        private bool HasNonReversalValidOut(DirectedLaneState st, HashSet<int> visited)
        {
            for (int i = 0; i < st.Outgoing.Count; i++)
            {
                var tr = st.Outgoing[i];
                if (!tr.IsReversalAtTerminus && _assigner.StateValidRoundTrip[tr.TargetStateId] && !visited.Contains(tr.TargetStateId))
                    return true;
            }
            return false;
        }

        private bool IsOppositeEdgeLanePresent(int stateId, HashSet<int> set)
        {
            int edgeIdx = _scanner.LaneStates[stateId].EdgeIndex;
            foreach (int existing in set)
            {
                if (_scanner.LaneStates[existing].EdgeIndex == edgeIdx)
                    return true;
            }
            return false;
        }

        private bool TryFindShortestDirectedPath(
            int startState,
            int goalState,
            HashSet<int> softAvoidStates,
            float maxCost,
            bool allowTwowayReversal,
            out List<int> path,
            out float pathLength)
        {
            path = null;
            pathLength = 0f;

            if (startState < 0 || goalState < 0)
                return false;

            if (startState == goalState)
            {
                path = new List<int> { startState };
                return true;
            }

            var dist = new Dictionary<int, float>();
            var trueLen = new Dictionary<int, float>();
            var parent = new Dictionary<int, int>();
            var visited = new HashSet<int>();
            var heap = new MinFloatHeap();

            dist[startState] = 0f;
            trueLen[startState] = 0f;
            heap.Push(startState, 0f);

            while (heap.Count > 0)
            {
                int cur = heap.PopMin();
                if (!visited.Add(cur))
                    continue;

                if (cur == goalState)
                {
                    path = new List<int>();
                    int trace = goalState;
                    while (true)
                    {
                        path.Add(trace);
                        if (trace == startState || !parent.TryGetValue(trace, out trace))
                            break;
                    }
                    path.Reverse();
                    pathLength = trueLen[goalState];
                    return true;
                }

                float curDist = dist[cur];
                float curRealLen = trueLen[cur];
                var curObj = _scanner.LaneStates[cur];

                for (int o = 0; o < curObj.Outgoing.Count; o++)
                {
                    var trans = curObj.Outgoing[o];
                    int nxt = trans.TargetStateId;
                    if (!_assigner.StateValidRoundTrip[nxt])
                        continue;

                    if (trans.IsReversalAtTerminus && !allowTwowayReversal)
                        continue;

                    var nxtObj = _scanner.LaneStates[nxt];
                    if (nxtObj.IsRestrictedTrack && nxt != goalState)
                        continue;
                    float realStep = nxtObj.Length + trans.TransitionCost;
                    float nxtRealLen = curRealLen + realStep;
                    if (nxtRealLen > maxCost)
                        continue;

                    // Soft penalty avoids overlapping exact outbound lanes when parallel return lanes exist
                    float penalty = (softAvoidStates != null && softAvoidStates.Contains(nxt)) ? 260f : 0f;
                    float nxtDist = curDist + realStep + penalty;

                    if (!dist.TryGetValue(nxt, out float prevBest) || nxtDist < prevBest)
                    {
                        dist[nxt] = nxtDist;
                        trueLen[nxt] = nxtRealLen;
                        parent[nxt] = cur;
                        heap.Push(nxt, nxtDist);
                    }
                }
            }

            return false;
        }

        private static List<int> CombineCycleStates(List<int> leg1, List<int> leg2)
        {
            var result = new List<int>(leg1.Count + leg2.Count);
            result.AddRange(leg1);
            for (int i = 1; i < leg2.Count; i++)
                result.Add(leg2[i]);
            return result;
        }

        private int CountUniqueSlotsInList(List<int> states, Dictionary<int, List<StopCandidateSlot>> slotsByStateId)
        {
            var seen = new HashSet<string>();
            for (int i = 0; i < states.Count; i++)
            {
                if (slotsByStateId.TryGetValue(states[i], out var slList))
                {
                    for (int k = 0; k < slList.Count; k++)
                        seen.Add(slList[k].SlotId);
                }
            }
            return seen.Count;
        }

        private PlannedRoute BuildPlannedRouteFromStateCycle(
            List<int> cycleStates,
            float totalLength,
            Dictionary<int, List<StopCandidateSlot>> slotsByStateId,
            Entity hubEnt,
            string lineType,
            int routeNum,
            int minStops,
            int maxStops)
        {
            if (cycleStates == null || cycleStates.Count < 2)
                return null;

            var collectedSlots = new List<StopCandidateSlot>();
            var seenSlotIds = new HashSet<string>();

            for (int i = 0; i < cycleStates.Count; i++)
            {
                int stId = cycleStates[i];
                if (!slotsByStateId.TryGetValue(stId, out var slotList))
                    continue;

                for (int sIdx = 0; sIdx < slotList.Count; sIdx++)
                {
                    var slot = slotList[sIdx];
                    if (collectedSlots.Count > 0 && collectedSlots[collectedSlots.Count - 1].SlotId == slot.SlotId)
                        continue;

                    // Keep sequential loop distinct without repeating origin stop at tail
                    if (i == cycleStates.Count - 1 && sIdx == slotList.Count - 1 && collectedSlots.Count > 0 && collectedSlots[0].SlotId == slot.SlotId)
                        continue;

                    if (seenSlotIds.Add(slot.SlotId))
                        collectedSlots.Add(slot);
                }
            }

            if (collectedSlots.Count < minStops)
                return null;

            // Evenly subsample intermediate stops if cycle exceeds maxStops (always keep index 0 and midpoint turnaround!)
            if (collectedSlots.Count > maxStops)
            {
                var thinned = new List<StopCandidateSlot>(maxStops);
                int midIdx = collectedSlots.Count / 2;
                float stride = (collectedSlots.Count - 1f) / math.max(1, maxStops - 1);
                var chosenIndices = new SortedSet<int> { 0, midIdx };
                for (int k = 1; chosenIndices.Count < maxStops && k < maxStops; k++)
                {
                    int pick = math.clamp((int)math.round(k * stride), 0, collectedSlots.Count - 1);
                    chosenIndices.Add(pick);
                }
                foreach (int idx in chosenIndices)
                    thinned.Add(collectedSlots[idx]);
                collectedSlots = thinned;
            }

            float3 hubPos = (hubEnt != Entity.Null && EntityManager.HasComponent<Game.Objects.Transform>(hubEnt))
                ? EntityManager.GetComponentData<Game.Objects.Transform>(hubEnt).m_Position
                : collectedSlots[0].Position;

            var plannedStops = new List<PlannedStopData>(collectedSlots.Count);
            for (int i = 0; i < collectedSlots.Count; i++)
            {
                var sl = collectedSlots[i];
                float3 rel = sl.Position - hubPos;
                float angle = math.degrees(math.atan2(rel.z, rel.x));
                float dist = math.length(rel.xz);

                plannedStops.Add(new PlannedStopData
                {
                    StopId = sl.SlotId,
                    Name = sl.Name,
                    Position = sl.Position,
                    Forward = sl.Forward,
                    TrackEdgeEntityIndex = sl.EdgeEntity.Index,
                    HubEntityIndex = hubEnt.Index,
                    AngleFromHub = angle,
                    DistFromHub = dist,
                    IsOutbound = i <= collectedSlots.Count / 2,
                    Enabled = true,
                    IsExisting = sl.IsExisting,
                    ExistingStopEntityIndex = sl.IsExisting ? sl.ExistingStopEntity.Index : 0,
                    PlacementKind = sl.PlacementKind,
                    TargetEdgeForward = sl.TargetEdgeForward,
                    HasTargetDirection = true
                });
            }

            // Sample full 3D track curve points across cycleStates for smooth preview overlay
            var pathPoints = new List<PlannedPathPoint>(cycleStates.Count * 2 + 1);
            for (int i = 0; i < cycleStates.Count; i++)
            {
                var st = _scanner.LaneStates[cycleStates[i]];
                if (i == 0)
                    AddPathPointIfFar(pathPoints, st.EntryPos);
                AddPathPointIfFar(pathPoints, st.MidPos);
                AddPathPointIfFar(pathPoints, st.ExitPos);
            }

            string hubLabel = GetEntityLabel(hubEnt, ModLocalization.Format("AutoTramLines.Status.LineName", "Tram {0}", routeNum));
            string lineName = ModLocalization.Format("AutoTramLines.Status.LineName", "Tram {0}", routeNum);
            if (!string.IsNullOrEmpty(hubLabel) && !hubLabel.StartsWith("Tram ", StringComparison.OrdinalIgnoreCase))
                lineName = $"{lineName} · {hubLabel}";

            return new PlannedRoute
            {
                RouteId = routeNum,
                Name = lineName,
                RouteNumber = routeNum,
                ColorHex = "#3182CE",
                ColorR = 49,
                ColorG = 130,
                ColorB = 206,
                HubEntityIndex = hubEnt.Index,
                HubName = hubLabel,
                LineType = lineType,
                TotalLengthMeters = totalLength,
                Enabled = true,
                Stops = plannedStops,
                PathPoints = pathPoints
            };
        }

        private static void AddPathPointIfFar(List<PlannedPathPoint> points, float3 pt)
        {
            if (points.Count > 0)
            {
                var last = points[points.Count - 1];
                float3 prev = new float3(last.x, last.y, last.z);
                if (math.distancesq(prev, pt) < 2.25f)
                    return;
            }
            points.Add(new PlannedPathPoint { x = pt.x, y = pt.y + 0.65f, z = pt.z });
        }

        private Entity ResolveHubForCycle(List<int> cycleStates, Entity fallbackHub)
        {
            for (int i = 0; i < cycleStates.Count; i++)
            {
                Entity edgeEnt = _scanner.LaneStates[cycleStates[i]].EdgeEntity;
                if (_assigner.EdgeToNearestHub.TryGetValue(edgeEnt, out Entity hub) && hub != Entity.Null)
                    return hub;
            }
            return fallbackHub;
        }

        private static void MarkPlannedRouteSlotsCovered(PlannedRoute planned, Dictionary<string, StopCandidateSlot> slotsById)
        {
            if (planned?.Stops == null || slotsById == null)
                return;

            for (int i = 0; i < planned.Stops.Count; i++)
            {
                if (slotsById.TryGetValue(planned.Stops[i].StopId, out var sl))
                    sl.Covered = true;
            }
        }

        private sealed class MinFloatHeap
        {
            private readonly List<(int node, float priority)> _items = new List<(int, float)>(64);
            public int Count => _items.Count;

            public void Push(int node, float priority)
            {
                _items.Add((node, priority));
                int idx = _items.Count - 1;
                while (idx > 0)
                {
                    int parent = (idx - 1) >> 1;
                    if (_items[parent].priority <= _items[idx].priority)
                        break;
                    (_items[parent], _items[idx]) = (_items[idx], _items[parent]);
                    idx = parent;
                }
            }

            public int PopMin()
            {
                int root = _items[0].node;
                int last = _items.Count - 1;
                _items[0] = _items[last];
                _items.RemoveAt(last);
                int idx = 0;
                int count = _items.Count;
                while (true)
                {
                    int left = (idx << 1) + 1;
                    int right = left + 1;
                    int smallest = idx;
                    if (left < count && _items[left].priority < _items[smallest].priority)
                        smallest = left;
                    if (right < count && _items[right].priority < _items[smallest].priority)
                        smallest = right;
                    if (smallest == idx)
                        break;
                    (_items[idx], _items[smallest]) = (_items[smallest], _items[idx]);
                    idx = smallest;
                }
                return root;
            }
        }
    }
}
