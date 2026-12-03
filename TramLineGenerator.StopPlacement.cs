using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Rendering;
using Game.Routes;
using Game.SceneFlow;
using Game.Tools;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Random = Unity.Mathematics.Random;

namespace AutoTramLines
{
    public partial class TramLineGenerator
    {
        private bool FindTramStopPrefabs(out List<Entity> allValidPrefabs, out Entity defaultPrefab)
        {
            allValidPrefabs = new List<Entity>();
            defaultPrefab = Entity.Null;

            if (_tramStopPrefabQuery.IsEmptyIgnoreFilter)
                return false;

            var discoveredModels = new List<StopModelInfo>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var activeDict = GameManager.instance?.localizationManager?.activeDictionary;

            using (var entities = _tramStopPrefabQuery.ToEntityArray(Allocator.Temp))
            using (var stopDatas = _tramStopPrefabQuery.ToComponentDataArray<TransportStopData>(Allocator.Temp))
            using (var routeConns = _tramStopPrefabQuery.ToComponentDataArray<RouteConnectionData>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity prefabEnt = entities[i];
                    var stopData = stopDatas[i];
                    var connData = routeConns[i];

                    if (stopData.m_TransportType != TransportType.Tram || !stopData.m_PassengerTransport)
                        continue;

                    if (connData.m_RouteConnectionType != RouteConnectionType.Track ||
                        (connData.m_RouteTrackType & TrackTypes.Tram) == 0)
                    {
                        continue;
                    }

                    string pName = GetPrefabName(prefabEnt);
                    if (string.IsNullOrEmpty(pName))
                        continue;

                    if (pName.IndexOf("Outside", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        pName.IndexOf("Placeholder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        pName.IndexOf("Integrated", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        pName.IndexOf("Platform", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    allValidPrefabs.Add(prefabEnt);
                    if (!seenNames.Add(pName))
                        continue;

                    bool isShelter = IsTramStopShelter(prefabEnt, pName);
                    bool isCustom = !IsBuiltInVanillaTramStopName(pName);

                    string title = pName;
                    if (activeDict != null && activeDict.TryGetValue($"Assets.NAME[{pName}]", out string locName) && !string.IsNullOrWhiteSpace(locName))
                    {
                        title = locName.Trim();
                    }

                    string subtitle = isCustom
                        ? ModLocalization.Translate("AutoTramLines.UI.Prefab.CustomSubtitle", "Custom Mod Tram Stop")
                        : (isShelter ? "Tram Shelter" : "Tram Stop Sign");

                    discoveredModels.Add(new StopModelInfo
                    {
                        PrefabName = pName,
                        Title = title,
                        Subtitle = subtitle,
                        Thumbnail = GetPrefabIcon(prefabEnt, "Media/Game/Icons/TramStop.svg"),
                        IsShelter = isShelter,
                        IsCustom = isCustom
                    });
                }
            }

            if (allValidPrefabs.Count == 0)
                return false;

            // Sort signs vs shelters consistently
            discoveredModels.Sort((a, b) =>
            {
                int customCmp = a.IsCustom.CompareTo(b.IsCustom);
                return customCmp != 0 ? customCmp : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            });

            if (HasStopModelListChanged(Mod.setting.DiscoveredStopPrefabs, discoveredModels))
            {
                Mod.setting.DiscoveredStopPrefabs.Clear();
                Mod.setting.DiscoveredStopPrefabs.AddRange(discoveredModels);
                Mod.setting.DiscoveredPrefabsVersion++;
                log.Info($"Discovered {discoveredModels.Count} tram stop prefab(s): {string.Join(", ", discoveredModels.ConvertAll(m => m.PrefabName))}");
            }

            defaultPrefab = allValidPrefabs[0];
            return true;
        }

        private static bool HasStopModelListChanged(List<StopModelInfo> a, List<StopModelInfo> b)
        {
            if (a.Count != b.Count)
                return true;

            for (int i = 0; i < a.Count; i++)
            {
                if (a[i].PrefabName != b[i].PrefabName ||
                    a[i].Title != b[i].Title ||
                    a[i].Thumbnail != b[i].Thumbnail ||
                    a[i].IsShelter != b[i].IsShelter)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsBuiltInVanillaTramStopName(string name)
        {
            return name.StartsWith("EU_TramStop", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("NA_TramStop", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("TramStop", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsTramStopShelter(Entity prefabEnt, string pName)
        {
            if (!string.IsNullOrEmpty(pName))
            {
                if (pName.IndexOf("Shelter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    pName.EndsWith("02", StringComparison.OrdinalIgnoreCase) ||
                    pName.IndexOf("Bicycle", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
                if (pName.IndexOf("Sign", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    pName.IndexOf("Pole", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    pName.EndsWith("01", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (EntityManager.HasComponent<ObjectGeometryData>(prefabEnt))
            {
                var geom = EntityManager.GetComponentData<ObjectGeometryData>(prefabEnt);
                return geom.m_Size.x >= 1.5f || geom.m_Size.z >= 1.5f;
            }

            return false;
        }

        private float GetStopSnapRadius(Entity prefabEnt, float netHeightMax = 3.0f)
        {
            if (prefabEnt != Entity.Null && EntityManager.HasComponent<ObjectGeometryData>(prefabEnt))
            {
                var geom = EntityManager.GetComponentData<ObjectGeometryData>(prefabEnt);
                // Matches CS2 AttachPositionSystem.FixAttachedPosition area-width check
                if ((geom.m_Flags & Game.Objects.GeometryFlags.Standing) != 0)
                {
                    float r = geom.m_LegSize.z * 0.5f + geom.m_LegOffset.y;
                    if (geom.m_LegSize.y <= netHeightMax)
                        r = math.max(r, geom.m_Size.z * 0.5f);
                    return r;
                }
                return geom.m_Size.z * 0.5f;
            }
            return 0.5f;
        }

        private List<Entity> ResolvePreferredStopPrefabs(List<Entity> allValidPrefabs)
        {
            string sel = Mod.setting != null ? Mod.setting.SelectedStopPrefab : "All";
            if (string.IsNullOrWhiteSpace(sel) || sel.Equals("All", StringComparison.OrdinalIgnoreCase))
                return new List<Entity>(allValidPrefabs);

            var selectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (sel.StartsWith("All:", StringComparison.OrdinalIgnoreCase))
            {
                string inner = sel.Substring(4).Trim('{', '}');
                foreach (string part in inner.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    selectedSet.Add(part.Trim());
            }
            else
            {
                foreach (string part in sel.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    selectedSet.Add(part.Trim());
            }

            var filtered = new List<Entity>();
            for (int i = 0; i < allValidPrefabs.Count; i++)
            {
                string pName = GetPrefabName(allValidPrefabs[i]);
                if (selectedSet.Contains(pName))
                    filtered.Add(allValidPrefabs[i]);
            }

            return filtered.Count > 0 ? filtered : new List<Entity>(allValidPrefabs);
        }

        private Entity PickStopPrefabForAreaWidth(
            float areaWidth,
            float areaSnapWidth,
            float netHeightMax,
            bool needsClearMedianBias,
            List<Entity> preferredPrefabs,
            List<Entity> allValidPrefabs,
            int seed)
        {
            float maxRadius = areaWidth * 0.50f;
            var biasedPreferred = new List<Entity>(preferredPrefabs.Count);
            var fittingPreferred = new List<Entity>(preferredPrefabs.Count);

            for (int i = 0; i < preferredPrefabs.Count; i++)
            {
                Entity cand = preferredPrefabs[i];
                float r = GetStopSnapRadius(cand, netHeightMax);
                if (r < maxRadius)
                {
                    fittingPreferred.Add(cand);
                    if (!needsClearMedianBias || (areaSnapWidth * 0.5f - r) >= 0.35f)
                        biasedPreferred.Add(cand);
                }
            }

            if (biasedPreferred.Count > 0)
                return biasedPreferred[math.abs(seed) % biasedPreferred.Count];

            if (needsClearMedianBias)
            {
                var biasedAll = new List<Entity>(allValidPrefabs.Count);
                for (int i = 0; i < allValidPrefabs.Count; i++)
                {
                    Entity cand = allValidPrefabs[i];
                    float r = GetStopSnapRadius(cand, netHeightMax);
                    if (r < maxRadius && (areaSnapWidth * 0.5f - r) >= 0.35f)
                        biasedAll.Add(cand);
                }
                if (biasedAll.Count > 0)
                    return biasedAll[math.abs(seed) % biasedAll.Count];
            }

            if (fittingPreferred.Count > 0)
                return fittingPreferred[math.abs(seed) % fittingPreferred.Count];

            // Fallback: pick narrowest stop prefab from all discovered stops if shelter exceeds narrow median width
            Entity narrowest = Entity.Null;
            float smallestRadius = float.MaxValue;
            for (int i = 0; i < allValidPrefabs.Count; i++)
            {
                float r = GetStopSnapRadius(allValidPrefabs[i], netHeightMax);
                if (r < smallestRadius)
                {
                    smallestRadius = r;
                    narrowest = allValidPrefabs[i];
                }
            }

            return narrowest != Entity.Null ? narrowest : (allValidPrefabs.Count > 0 ? allValidPrefabs[0] : Entity.Null);
        }

        private string GetPrefabName(Entity e)
        {
            if (_prefabSystem != null && e != Entity.Null)
            {
                if (_prefabSystem.TryGetPrefab<PrefabBase>(e, out var pBase) && pBase != null)
                    return pBase.name ?? "";
                return _prefabSystem.GetPrefabName(e) ?? "";
            }
            return "";
        }

        private string GetPrefabIcon(Entity e, string fallbackIcon)
        {
            if (_prefabSystem != null && e != Entity.Null && _prefabSystem.TryGetPrefab<PrefabBase>(e, out var pBase) && pBase != null)
            {
                if (pBase.TryGet<UIObject>(out var uiObj) && uiObj != null && !string.IsNullOrEmpty(uiObj.m_Icon))
                    return uiObj.m_Icon;
                string thumb = ImageSystem.GetThumbnail(pBase);
                if (!string.IsNullOrEmpty(thumb))
                    return thumb;
            }
            return fallbackIcon;
        }

        private struct StopAreaPlacement
        {
            public float3 Position;
            public float3 StopForward;
            public float3 ToTrackDirXZ;
            public string PlacementKind;
            public float AreaWidth;
            public float AreaSnapWidth;
            public float NetHeightMax;
            public bool HasOpposingTrackAcrossMedian;
        }

        private bool TryResolveStopAreaAndTrackMetrics(
            TramEdgeRecord edgeRec,
            bool edgeForwardTravel,
            float clampedEdgeT,
            out StopAreaPlacement placement)
        {
            placement = default;
            Entity edgeEnt = edgeRec.EdgeEntity;
            if (!EntityManager.HasComponent<Curve>(edgeEnt))
                return false;

            var curve = EntityManager.GetComponentData<Curve>(edgeEnt);
            float3 centerPos = MathUtils.Position(curve.m_Bezier, clampedEdgeT);
            float3 edgeTangent = math.normalizesafe(MathUtils.Tangent(curve.m_Bezier, clampedEdgeT), new float3(0f, 0f, 1f));
            float2 tanXZ = math.normalizesafe(edgeTangent.xz, new float2(0f, 1f));
            float2 rightXZ = new float2(tanXZ.y, -tanXZ.x);

            placement.Position = edgeRec.MidPos;
            placement.StopForward = edgeForwardTravel ? edgeTangent : -edgeTangent;
            placement.ToTrackDirXZ = new float3(rightXZ.x, 0f, rightXZ.y);
            placement.PlacementKind = "Curbside";
            placement.AreaWidth = math.max(edgeRec.MedianAreaWidth, edgeRec.OuterAreaWidth);
            placement.AreaSnapWidth = placement.AreaWidth;
            placement.NetHeightMax = 3.0f;

            if (!EntityManager.HasComponent<Composition>(edgeEnt))
                return false;

            Entity compEnt = EntityManager.GetComponentData<Composition>(edgeEnt).m_Edge;
            if (compEnt == Entity.Null || !EntityManager.Exists(compEnt))
                return false;

            if (EntityManager.HasComponent<NetCompositionData>(compEnt))
                placement.NetHeightMax = EntityManager.GetComponentData<NetCompositionData>(compEnt).m_HeightRange.max;

            float trackLatX = 0f;
            float trackY = 0f;
            bool foundTrackLane = false;
            float bestDirMatch = -1f;
            bool hasOpposingLane = false;

            if (EntityManager.HasBuffer<NetCompositionLane>(compEnt))
            {
                var compLanes = EntityManager.GetBuffer<NetCompositionLane>(compEnt);
                for (int i = 0; i < compLanes.Length; i++)
                {
                    var cl = compLanes[i];
                    if ((cl.m_Flags & LaneFlags.Track) == 0)
                        continue;

                    if (cl.m_Lane == Entity.Null || !EntityManager.HasComponent<TrackLaneData>(cl.m_Lane))
                        continue;

                    if ((EntityManager.GetComponentData<TrackLaneData>(cl.m_Lane).m_TrackTypes & TrackTypes.Tram) == 0)
                        continue;

                    bool isTwoway = (cl.m_Flags & LaneFlags.Twoway) != 0;
                    bool isInverted = (cl.m_Flags & LaneFlags.Invert) != 0;
                    bool laneGoesEdgeForward = !isInverted;
                    if (!isTwoway && laneGoesEdgeForward != edgeForwardTravel)
                    {
                        hasOpposingLane = true;
                        continue;
                    }

                    float matchScore = isTwoway ? 1.5f : 3.0f;
                    if (!foundTrackLane || matchScore > bestDirMatch)
                    {
                        foundTrackLane = true;
                        bestDirMatch = matchScore;
                        trackLatX = cl.m_Position.x;
                        trackY = cl.m_Position.y;
                    }
                }
            }

            if (!foundTrackLane)
                return false;

            if (!EntityManager.HasBuffer<NetCompositionArea>(compEnt))
                return false;

            bool preferMedian = Mod.setting == null || Mod.setting.PreferMedianStops;
            var areas = EntityManager.GetBuffer<NetCompositionArea>(compEnt);

            bool foundArea = false;
            NetCompositionArea bestArea = default;
            float bestAreaScore = float.MinValue;

            for (int a = 0; a < areas.Length; a++)
            {
                var area = areas[a];
                if ((area.m_Flags & NetAreaFlags.Buildable) == 0 || area.m_Width < 1.15f)
                    continue;

                // WaypointConnectionSystem.FindLane fails beyond 10m from track
                float clampedAreaTrackX = math.clamp(trackLatX, area.m_Position.x - area.m_Width * 0.45f, area.m_Position.x + area.m_Width * 0.45f);
                if (math.abs(clampedAreaTrackX - trackLatX) > 9.5f)
                    continue;

                bool isMedian = (area.m_Flags & NetAreaFlags.Median) != 0;
                float distToTrack = math.abs(area.m_Position.x - trackLatX);

                float score = -distToTrack;
                if (preferMedian && isMedian && distToTrack <= 7.0f)
                {
                    score += 50f;
                }
                else if (!preferMedian && !isMedian)
                {
                    score += 30f;
                }

                // Prefer buildable area on the same half of road / closest outer curb for double track
                if (!isMedian && math.abs(trackLatX) > 0.5f && math.sign(area.m_Position.x) == math.sign(trackLatX))
                {
                    score += 12f;
                }

                if (score > bestAreaScore)
                {
                    bestAreaScore = score;
                    bestArea = area;
                    foundArea = true;
                }
            }

            if (!foundArea)
                return false;

            bool pickedMedian = (bestArea.m_Flags & NetAreaFlags.Median) != 0;
            placement.PlacementKind = pickedMedian ? "Median" : "Curbside";
            placement.AreaWidth = bestArea.m_Width;
            placement.AreaSnapWidth = bestArea.m_SnapWidth > 0.01f ? bestArea.m_SnapWidth : bestArea.m_Width;
            placement.HasOpposingTrackAcrossMedian = pickedMedian && hasOpposingLane && math.abs(trackLatX - bestArea.m_Position.x) < 12.0f;

            // Strongly bias toward trackside edge of the chosen area so both AttachPositionSystem.SnapRouteLane
            // and WaypointConnectionSystem.FindLane snap to the exact intended directional tram track.
            float clampedTargetX = math.clamp(trackLatX, bestArea.m_Position.x - bestArea.m_Width * 0.45f, bestArea.m_Position.x + bestArea.m_Width * 0.45f);
            float targetLatX = math.lerp(bestArea.m_Position.x, clampedTargetX, 0.85f);

            float3 pos = centerPos;
            pos.x += rightXZ.x * targetLatX;
            pos.z += rightXZ.y * targetLatX;
            pos.y += math.max(bestArea.m_Position.y, trackY);
            placement.Position = pos;

            float latDelta = trackLatX - bestArea.m_Position.x;
            float sign = math.abs(latDelta) >= 0.05f ? math.sign(latDelta) : 1f;
            placement.ToTrackDirXZ = math.normalizesafe(new float3(rightXZ.x * sign, 0f, rightXZ.y * sign), new float3(0f, 0f, 1f));
            return true;
        }

        private static readonly float[] TramCurbShiftMeters = { 16f, -16f, 24f, -24f, 36f, -36f };

        private bool HasConflictingNonTramStopNearPosition(Entity edgeEntity, float3 candidatePos, bool candidateIsMedian, float minClearance = 14f)
        {
            if (edgeEntity == Entity.Null || !EntityManager.Exists(edgeEntity))
                return false;

            float2 candOutwardXZ = default;
            if (EntityManager.HasComponent<Curve>(edgeEntity))
            {
                var curve = EntityManager.GetComponentData<Curve>(edgeEntity);
                MathUtils.Distance(curve.m_Bezier.xz, candidatePos.xz, out float candT);
                float3 candCenter = MathUtils.Position(curve.m_Bezier, candT);
                candOutwardXZ = candidatePos.xz - candCenter.xz;
            }

            if (HasConflictingNonTramStopOnEdge(edgeEntity, candidatePos, candOutwardXZ, candidateIsMedian, minClearance))
                return true;

            if (!EntityManager.HasComponent<Edge>(edgeEntity))
                return false;

            var edge = EntityManager.GetComponentData<Edge>(edgeEntity);
            Entity[] nodes = { edge.m_Start, edge.m_End };
            for (int n = 0; n < nodes.Length; n++)
            {
                Entity node = nodes[n];
                if (node == Entity.Null || !EntityManager.Exists(node) || !EntityManager.HasBuffer<ConnectedEdge>(node))
                    continue;

                var connected = EntityManager.GetBuffer<ConnectedEdge>(node);
                for (int c = 0; c < connected.Length; c++)
                {
                    Entity adjEdge = connected[c].m_Edge;
                    if (adjEdge == Entity.Null || adjEdge == edgeEntity || !EntityManager.Exists(adjEdge))
                        continue;

                    if (HasConflictingNonTramStopOnEdge(adjEdge, candidatePos, candOutwardXZ, candidateIsMedian, minClearance))
                        return true;
                }
            }

            return false;
        }

        private bool HasConflictingNonTramStopOnEdge(Entity edgeEntity, float3 candidatePos, float2 candOutwardXZ, bool candidateIsMedian, float minClearance)
        {
            if (edgeEntity == Entity.Null || !EntityManager.Exists(edgeEntity) || !EntityManager.HasBuffer<Game.Objects.SubObject>(edgeEntity))
                return false;

            var subObjects = EntityManager.GetBuffer<Game.Objects.SubObject>(edgeEntity);
            if (subObjects.Length == 0)
                return false;

            bool hasCurve = EntityManager.HasComponent<Curve>(edgeEntity);
            Curve roadCurve = hasCurve ? EntityManager.GetComponentData<Curve>(edgeEntity) : default;
            bool hasOutward = math.lengthsq(candOutwardXZ) > 0.001f;

            for (int i = 0; i < subObjects.Length; i++)
            {
                Entity subEnt = subObjects[i].m_SubObject;
                if (subEnt == Entity.Null || !EntityManager.Exists(subEnt) || EntityManager.HasComponent<Deleted>(subEnt))
                    continue;

                if (!EntityManager.HasComponent<Game.Routes.TransportStop>(subEnt) || !EntityManager.HasComponent<PrefabRef>(subEnt))
                    continue;

                Entity prefab = EntityManager.GetComponentData<PrefabRef>(subEnt).m_Prefab;
                if (prefab == Entity.Null || !EntityManager.HasComponent<TransportStopData>(prefab))
                    continue;

                var td = EntityManager.GetComponentData<TransportStopData>(prefab);
                if (td.m_TransportType == TransportType.Tram)
                    continue;

                if (!EntityManager.HasComponent<Game.Objects.Transform>(subEnt))
                    continue;

                float3 subPos = EntityManager.GetComponentData<Game.Objects.Transform>(subEnt).m_Position;
                float dist = math.distance(subPos.xz, candidatePos.xz);
                if (dist < 6f)
                    return true;

                if (dist >= minClearance)
                    continue;

                if (candidateIsMedian)
                    continue;

                if (!hasOutward || !hasCurve)
                    return true;

                MathUtils.Distance(roadCurve.m_Bezier.xz, subPos.xz, out float subT);
                float3 subCenter = MathUtils.Position(roadCurve.m_Bezier, subT);
                float2 subOffsetXZ = subPos.xz - subCenter.xz;
                if (math.lengthsq(subOffsetXZ) < 1.8f * 1.8f)
                    continue;

                if (math.dot(subOffsetXZ, candOutwardXZ) >= 0f)
                    return true;
            }

            return false;
        }

        private bool TryFindNonConflictingShiftedStopMetrics(
            TramEdgeRecord edgeRec,
            bool edgeForwardTravel,
            float initialEdgeT,
            float minT,
            float maxT,
            out float shiftedEdgeT,
            out StopAreaPlacement placement)
        {
            shiftedEdgeT = initialEdgeT;
            placement = default;

            if (edgeRec == null || edgeRec.Length <= 20f)
                return false;

            for (int i = 0; i < TramCurbShiftMeters.Length; i++)
            {
                float candT = math.clamp(initialEdgeT + TramCurbShiftMeters[i] / edgeRec.Length, minT, maxT);
                if (math.abs(candT - initialEdgeT) * edgeRec.Length < 8f)
                    continue;

                if (!TryResolveStopAreaAndTrackMetrics(edgeRec, edgeForwardTravel, candT, out var candPlacement))
                    continue;

                if (!HasConflictingNonTramStopNearPosition(edgeRec.EdgeEntity, candPlacement.Position, candPlacement.PlacementKind == "Median"))
                {
                    shiftedEdgeT = candT;
                    placement = candPlacement;
                    return true;
                }
            }

            return false;
        }

        private bool ComputeStopPoseOnEdge(
            TramEdgeRecord edgeRec,
            bool edgeForwardTravel,
            float edgeT,
            out float3 stopPos,
            out float3 stopForward,
            out string placementKind,
            out float selectedAreaWidth)
        {
            if (TryResolveStopAreaAndTrackMetrics(edgeRec, edgeForwardTravel, math.clamp(edgeT, 0.15f, 0.85f), out var placement))
            {
                stopPos = placement.Position;
                stopForward = placement.StopForward;
                placementKind = placement.PlacementKind;
                selectedAreaWidth = placement.AreaWidth;
                return true;
            }

            stopPos = edgeRec.MidPos;
            stopForward = edgeForwardTravel ? edgeRec.TangentMid : -edgeRec.TangentMid;
            placementKind = "Curbside";
            selectedAreaWidth = math.max(edgeRec.MedianAreaWidth, edgeRec.OuterAreaWidth);
            return false;
        }

        private bool TryBuildPlannedTramStop(PlannedStopData plannedStop, out Entity stopEntity, out Entity attachedEdge)
        {
            stopEntity = Entity.Null;
            attachedEdge = Entity.Null;

            if (!FindTramStopPrefabs(out var allPrefabs, out _))
                return false;

            TramEdgeRecord edgeRec = null;
            for (int e = 0; e < _scanner.TramEdges.Count; e++)
            {
                if (_scanner.TramEdges[e].EdgeEntity.Index == plannedStop.TrackEdgeEntityIndex)
                {
                    edgeRec = _scanner.TramEdges[e];
                    break;
                }
            }

            if (edgeRec == null || !EntityManager.Exists(edgeRec.EdgeEntity) || !EntityManager.HasComponent<Curve>(edgeRec.EdgeEntity))
                return false;

            Entity edgeEnt = edgeRec.EdgeEntity;
            attachedEdge = edgeEnt;

            var curve = EntityManager.GetComponentData<Curve>(edgeEnt);
            MathUtils.Distance(curve.m_Bezier.xz, plannedStop.Position.xz, out float edgeT);
            edgeT = math.clamp(edgeT, 0.1f, 0.9f);

            float3 edgeTangent = math.normalizesafe(MathUtils.Tangent(curve.m_Bezier, edgeT), new float3(0f, 0f, 1f));
            bool edgeForwardTravel = plannedStop.HasTargetDirection
                ? plannedStop.TargetEdgeForward
                : math.dot(plannedStop.Forward.xz, edgeTangent.xz) >= 0f;

            float areaWidth = edgeRec.HasMedianArea && plannedStop.PlacementKind == "Median"
                ? edgeRec.MedianAreaWidth
                : math.max(edgeRec.OuterAreaWidth, edgeRec.MedianAreaWidth);
            if (areaWidth < 1.15f)
                areaWidth = 3.0f;

            float areaSnapWidth = areaWidth;
            float netHeightMax = 3.0f;
            bool needsClearMedianBias = plannedStop.PlacementKind == "Median";
            float3 placePos = plannedStop.Position;
            float3 toTrack;

            if (TryResolveStopAreaAndTrackMetrics(edgeRec, edgeForwardTravel, edgeT, out var resolved))
            {
                if (HasConflictingNonTramStopNearPosition(edgeEnt, resolved.Position, resolved.PlacementKind == "Median"))
                {
                    if (!TryFindNonConflictingShiftedStopMetrics(edgeRec, edgeForwardTravel, edgeT, 0.1f, 0.9f, out float shiftedT, out var altResolved))
                        return false;
                    edgeT = shiftedT;
                    resolved = altResolved;
                }
                areaWidth = math.max(1.15f, resolved.AreaWidth);
                areaSnapWidth = math.max(1.15f, resolved.AreaSnapWidth);
                netHeightMax = resolved.NetHeightMax;
                needsClearMedianBias = resolved.HasOpposingTrackAcrossMedian;
                placePos = resolved.Position;
                toTrack = resolved.ToTrackDirXZ;
            }
            else
            {
                if (HasConflictingNonTramStopNearPosition(edgeEnt, placePos, plannedStop.PlacementKind == "Median"))
                    return false;
                float2 tanXZ = math.normalizesafe(edgeTangent.xz, new float2(0f, 1f));
                float2 rightXZ = new float2(tanXZ.y, -tanXZ.x);
                toTrack = math.normalizesafe(new float3(rightXZ.x, 0f, rightXZ.y), new float3(0f, 0f, 1f));
            }

            var preferred = ResolvePreferredStopPrefabs(allPrefabs);
            int seed = (edgeEnt.Index * 73856093) ^ (int)(placePos.x * 13f) ^ (int)(placePos.z * 31f);
            Entity prefabEnt = PickStopPrefabForAreaWidth(areaWidth, areaSnapWidth, netHeightMax, needsClearMedianBias, preferred, allPrefabs, seed);
            if (prefabEnt == Entity.Null || !EntityManager.HasComponent<ObjectData>(prefabEnt))
                return false;

            var objectData = EntityManager.GetComponentData<ObjectData>(prefabEnt);
            if (!objectData.m_Archetype.Valid)
                return false;

            quaternion rot = quaternion.LookRotationSafe(toTrack, new float3(0f, 1f, 0f));

            stopEntity = EntityManager.CreateEntity(objectData.m_Archetype);
            EntityManager.SetComponentData(stopEntity, new PrefabRef(prefabEnt));
            EntityManager.SetComponentData(stopEntity, new Game.Objects.Transform(placePos, rot));

            if (EntityManager.HasComponent<PseudoRandomSeed>(stopEntity))
            {
                ushort randSeed = (ushort)(((uint)stopEntity.Index * 73856093u ^ (uint)prefabEnt.Index * 19349663u) | 1u);
                EntityManager.SetComponentData(stopEntity, new PseudoRandomSeed(randSeed));
            }

            if (EntityManager.HasComponent<ObjectGeometryData>(prefabEnt))
            {
                var geomData = EntityManager.GetComponentData<ObjectGeometryData>(prefabEnt);
                if ((geomData.m_Flags & Game.Objects.GeometryFlags.Physical) != 0 &&
                    !EntityManager.HasComponent<Game.Objects.Surface>(stopEntity))
                {
                    EntityManager.AddComponentData(stopEntity, default(Game.Objects.Surface));
                }
            }

            SyncStopElevationWithEdge(stopEntity, edgeEnt);

            if (EntityManager.HasComponent<CustomMeshColor>(stopEntity))
                EntityManager.SetComponentEnabled<CustomMeshColor>(stopEntity, false);

            if (EntityManager.HasComponent<TransportStopData>(prefabEnt))
            {
                var sd = EntityManager.GetComponentData<TransportStopData>(prefabEnt);
                EntityManager.SetComponentData(stopEntity, new Game.Routes.TransportStop
                {
                    m_ComfortFactor = sd.m_ComfortFactor,
                    m_LoadingFactor = sd.m_LoadingFactor
                });
            }
            else
            {
                EntityManager.SetComponentData(stopEntity, new Game.Routes.TransportStop { m_ComfortFactor = 0.5f, m_LoadingFactor = 1.0f });
            }

            if (!EntityManager.HasComponent<Attached>(stopEntity))
                EntityManager.AddComponentData(stopEntity, new Attached(edgeEnt, Entity.Null, edgeT));
            else
                EntityManager.SetComponentData(stopEntity, new Attached(edgeEnt, Entity.Null, edgeT));

            if (EntityManager.HasComponent<Game.Common.Owner>(stopEntity))
                EntityManager.RemoveComponent<Game.Common.Owner>(stopEntity);

            DynamicBuffer<Game.Objects.SubObject> subObjects = EntityManager.HasBuffer<Game.Objects.SubObject>(edgeEnt)
                ? EntityManager.GetBuffer<Game.Objects.SubObject>(edgeEnt)
                : EntityManager.AddBuffer<Game.Objects.SubObject>(edgeEnt);

            bool alreadyListed = false;
            for (int s = 0; s < subObjects.Length; s++)
            {
                if (subObjects[s].m_SubObject == stopEntity)
                {
                    alreadyListed = true;
                    break;
                }
            }
            if (!alreadyListed)
                subObjects.Add(new Game.Objects.SubObject(stopEntity));

            if (!EntityManager.HasComponent<Game.Routes.TramStop>(stopEntity))
                EntityManager.AddComponentData(stopEntity, default(Game.Routes.TramStop));

            if (!EntityManager.HasBuffer<ConnectedRoute>(stopEntity))
                EntityManager.AddBuffer<ConnectedRoute>(stopEntity);

            if (!EntityManager.HasComponent<BoardingVehicle>(stopEntity))
                EntityManager.AddComponentData(stopEntity, default(BoardingVehicle));

            if (!EntityManager.HasComponent<Game.Objects.Object>(stopEntity))
                EntityManager.AddComponentData(stopEntity, default(Game.Objects.Object));
            if (!EntityManager.HasComponent<Created>(stopEntity))
                EntityManager.AddComponentData(stopEntity, default(Created));
            if (!EntityManager.HasComponent<Updated>(stopEntity))
                EntityManager.AddComponentData(stopEntity, default(Updated));
            if (!EntityManager.HasComponent<BatchesUpdated>(stopEntity))
                EntityManager.AddComponentData(stopEntity, default(BatchesUpdated));

            if (!string.IsNullOrWhiteSpace(plannedStop.Name))
            {
                QueueCustomName(stopEntity, plannedStop.Name);
            }

            return true;
        }

        private void SyncStopElevationWithEdge(Entity stopEntity, Entity edgeEntity)
        {
            if (!EntityManager.HasComponent<Game.Net.Elevation>(edgeEntity))
                return;

            var netElev = EntityManager.GetComponentData<Game.Net.Elevation>(edgeEntity).m_Elevation;
            float avgElev = (netElev.x + netElev.y) * 0.5f;
            if (math.abs(avgElev) < 0.05f)
                return;

            if (!EntityManager.HasComponent<Game.Objects.Elevation>(stopEntity))
                EntityManager.AddComponentData(stopEntity, new Game.Objects.Elevation(avgElev, ElevationFlags.OnGround));
            else
                EntityManager.SetComponentData(stopEntity, new Game.Objects.Elevation(avgElev, ElevationFlags.OnGround));
        }

        private void MarkTrackAndConnectionSubLanesUpdated(Entity netEntity)
        {
            if (netEntity == Entity.Null || !EntityManager.Exists(netEntity) || !EntityManager.HasBuffer<Game.Net.SubLane>(netEntity))
                return;

            var lanesToUpdate = new List<Entity>();
            var subLanes = EntityManager.GetBuffer<Game.Net.SubLane>(netEntity);
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity subLane = subLanes[i].m_SubLane;
                if (subLane == Entity.Null || !EntityManager.Exists(subLane))
                    continue;
                if (EntityManager.HasComponent<Created>(subLane)
                    || EntityManager.HasComponent<Deleted>(subLane)
                    || EntityManager.HasComponent<Temp>(subLane)
                    || EntityManager.HasComponent<Updated>(subLane))
                    continue;

                bool isTrackOrConnection = EntityManager.HasComponent<Game.Net.TrackLane>(subLane)
                    || (EntityManager.HasComponent<Game.Net.ConnectionLane>(subLane) && !EntityManager.HasComponent<SlaveLane>(subLane));
                if (isTrackOrConnection)
                    lanesToUpdate.Add(subLane);
            }

            for (int i = 0; i < lanesToUpdate.Count; i++)
                EntityManager.AddComponentData(lanesToUpdate[i], default(Updated));
        }

        private void MarkEdgeAndNodesUpdated(Entity edgeEntity)
        {
            if (edgeEntity == Entity.Null || !EntityManager.Exists(edgeEntity) || EntityManager.HasComponent<Deleted>(edgeEntity))
                return;

            MarkEdgesUpdatedWithNodes(new[] { edgeEntity });
        }

        private void MarkEdgesUpdatedWithNodes(IEnumerable<Entity> edgeEntities)
        {
            if (edgeEntities == null)
                return;

            var primaryEdges = new HashSet<Entity>();
            foreach (var edge in edgeEntities)
                CollectValidNetEntity(edge, primaryEdges);

            if (primaryEdges.Count == 0)
                return;

            var directNodes = new HashSet<Entity>();
            var neighborEdges = new HashSet<Entity>();
            var farNodes = new HashSet<Entity>();

            foreach (var edgeEntity in primaryEdges)
                CollectEdgeEndpointsAndMidNodes(edgeEntity, directNodes);

            foreach (var nodeEntity in directNodes)
            {
                if (!EntityManager.HasBuffer<ConnectedEdge>(nodeEntity))
                    continue;

                var connectedEdges = EntityManager.GetBuffer<ConnectedEdge>(nodeEntity);
                for (int i = 0; i < connectedEdges.Length; i++)
                {
                    Entity adjEdge = connectedEdges[i].m_Edge;
                    if (!primaryEdges.Contains(adjEdge))
                        CollectValidNetEntity(adjEdge, neighborEdges);
                }
            }

            foreach (var adjEdge in neighborEdges)
                CollectEdgeEndpointsAndMidNodes(adjEdge, farNodes, excludeNodes: directNodes);

            // Apply structural ECS tag changes only after all DynamicBuffer reads finish.
            // Updating primaryEdges + directNodes + neighborEdges + farNodes prevents
            // GeometrySystem.InitializeNodeGeometryJob partial clamping (seam cuts at shared nodes)
            // while keeping far-end PathNodes consistent in LanesModifiedSystem.
            foreach (var edgeEntity in primaryEdges)
            {
                if (EntityManager.HasComponent<Game.Objects.SubObjectsUpdated>(edgeEntity))
                    EntityManager.RemoveComponent<Game.Objects.SubObjectsUpdated>(edgeEntity);

                MarkNetEntityUpdatedIfValid(edgeEntity, includeBatches: true);
                MarkTrackAndConnectionSubLanesUpdated(edgeEntity);
            }

            foreach (var nodeEntity in directNodes)
            {
                MarkNetEntityUpdatedIfValid(nodeEntity, includeBatches: true);
                MarkTrackAndConnectionSubLanesUpdated(nodeEntity);
            }

            foreach (var adjEdge in neighborEdges)
            {
                MarkNetEntityUpdatedIfValid(adjEdge, includeBatches: true);
                MarkTrackAndConnectionSubLanesUpdated(adjEdge);
            }

            foreach (var farNode in farNodes)
            {
                MarkNetEntityUpdatedIfValid(farNode, includeBatches: false);
                MarkTrackAndConnectionSubLanesUpdated(farNode);
            }
        }

        private void CollectEdgeEndpointsAndMidNodes(Entity edgeEntity, HashSet<Entity> targetNodes, HashSet<Entity> excludeNodes = null)
        {
            if (EntityManager.HasComponent<Edge>(edgeEntity))
            {
                var edge = EntityManager.GetComponentData<Edge>(edgeEntity);
                if (excludeNodes == null || !excludeNodes.Contains(edge.m_Start))
                    CollectValidNetEntity(edge.m_Start, targetNodes);
                if (excludeNodes == null || !excludeNodes.Contains(edge.m_End))
                    CollectValidNetEntity(edge.m_End, targetNodes);
            }

            if (EntityManager.HasBuffer<ConnectedNode>(edgeEntity))
            {
                var connectedNodes = EntityManager.GetBuffer<ConnectedNode>(edgeEntity);
                for (int i = 0; i < connectedNodes.Length; i++)
                {
                    Entity midNode = connectedNodes[i].m_Node;
                    if (excludeNodes == null || !excludeNodes.Contains(midNode))
                        CollectValidNetEntity(midNode, targetNodes);
                }
            }
        }

        private bool CollectValidNetEntity(Entity entity, HashSet<Entity> target)
        {
            if (entity == Entity.Null || !EntityManager.Exists(entity) ||
                EntityManager.HasComponent<Deleted>(entity) || EntityManager.HasComponent<Temp>(entity))
            {
                return false;
            }

            target.Add(entity);
            return true;
        }

        private void MarkNetEntityUpdatedIfValid(Entity entity, bool includeBatches)
        {
            if (entity == Entity.Null || !EntityManager.Exists(entity) ||
                EntityManager.HasComponent<Deleted>(entity) || EntityManager.HasComponent<Temp>(entity))
            {
                return;
            }

            if (!EntityManager.HasComponent<Created>(entity) && !EntityManager.HasComponent<Updated>(entity))
                EntityManager.AddComponentData(entity, default(Updated));

            if (includeBatches && !EntityManager.HasComponent<BatchesUpdated>(entity))
                EntityManager.AddComponentData(entity, default(BatchesUpdated));
        }

        public string GetTrackStreetName(Entity edgeEntity)
        {
            if (edgeEntity == Entity.Null || !EntityManager.Exists(edgeEntity))
                return null;

            _nameSystem ??= World.GetOrCreateSystemManaged<NameSystem>();
            try
            {
                if (EntityManager.HasComponent<Aggregated>(edgeEntity))
                {
                    Entity agg = EntityManager.GetComponentData<Aggregated>(edgeEntity).m_Aggregate;
                    if (agg != Entity.Null && EntityManager.Exists(agg))
                    {
                        string aggName = _nameSystem?.GetRenderedLabelName(agg);
                        if (IsValidStreetLabel(aggName))
                            return aggName.Trim();
                    }
                }

                string direct = _nameSystem?.GetRenderedLabelName(edgeEntity);
                if (IsValidStreetLabel(direct))
                    return direct.Trim();

                if (BuildingUtils.GetAddress(EntityManager, Entity.Null, edgeEntity, 0.5f, out Entity addrRoad, out _) &&
                    addrRoad != Entity.Null && EntityManager.Exists(addrRoad))
                {
                    string addrName = _nameSystem?.GetRenderedLabelName(addrRoad);
                    if (IsValidStreetLabel(addrName))
                        return addrName.Trim();
                }
            }
            catch
            {
                // Ignore name formatting errors
            }
            return null;
        }

        private static bool IsValidStreetLabel(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return false;
            return !s.StartsWith("Assets.") && !s.StartsWith("Roads.") && !s.StartsWith("SubServices.") && !s.StartsWith("Common.");
        }

        // --- Standalone Stops Generator, Clear Unused, & Delete All ---

        private void ExecutePlaceStandaloneStops(Entity districtFilter)
        {
            _assigner.AnalyzeNow();
            string districtName = GetDistrictDisplayName(districtFilter);

            if (!FindTramStopPrefabs(out _, out _))
            {
                ProgressText = ModLocalization.Translate("AutoTramLines.Status.ErrNoStopPrefab", "Error: No valid tram stop prefabs found.");
                PlanRevision++;
                return;
            }

            float targetSpacing = math.max(60f, Mod.setting != null ? Mod.setting.TargetStopSpacing : 280f);
            bool skipDeadEnds = Mod.setting == null || Mod.setting.SkipDeadEnds;
            float deadEndThreshold = Mod.setting != null ? math.max(10f, Mod.setting.DeadEndLengthThreshold) : 250f;
            bool hasAnyDepot = _depotFinder.TramDepots.Count > 0;

            var existingAnchors = CollectExistingStopAnchors();
            int preservedCount = existingAnchors.Count;

            var eligibleEdges = new HashSet<int>();
            for (int e = 0; e < _scanner.TramEdges.Count; e++)
            {
                var rec = _scanner.TramEdges[e];
                if (!rec.IsStopCandidateEdge || rec.IsBuildingOwned || rec.IsTunnelOrBlocked)
                    continue;
                if (!IsEdgeInDistrict(rec.EdgeEntity, districtFilter))
                    continue;
                if (skipDeadEnds && hasAnyDepot && _assigner.DeadEndStubEdgeIndices.Contains(e))
                {
                    bool exceedsThreshold = _assigner.DeadEndStubLengthByEdge.TryGetValue(e, out float stubLen) && stubLen > deadEndThreshold;
                    if (!exceedsThreshold)
                        continue;
                }

                eligibleEdges.Add(e);
            }

            var generated = GenerateUniformCorridorStops(eligibleEdges, existingAnchors, targetSpacing, null);
            string fallbackTrack = ModLocalization.Translate("AutoTramLines.Status.TrackFallback", "Tram Track");
            string stopPrefix = ModLocalization.Translate("AutoTramLines.Status.NewStopPrefix", "New Tram Stop");

            int placedCount = 0;
            var updatedEdges = new HashSet<Entity>();
            for (int i = 0; i < generated.Count; i++)
            {
                var gen = generated[i];
                var rec = gen.EdgeRec;
                string street = GetTrackStreetName(rec.EdgeEntity) ?? fallbackTrack;
                var tempStop = new PlannedStopData
                {
                    StopId = $"standalone_{rec.EdgeEntity.Index}_{(gen.TargetEdgeForward ? 1 : 0)}_{i}",
                    Name = $"{stopPrefix} {street}",
                    Position = gen.Position,
                    Forward = gen.Forward,
                    TrackEdgeEntityIndex = rec.EdgeEntity.Index,
                    PlacementKind = gen.PlacementKind,
                    TargetEdgeForward = gen.TargetEdgeForward,
                    HasTargetDirection = true
                };

                if (TryBuildPlannedTramStop(tempStop, out _, out Entity attachedEdge))
                {
                    placedCount++;
                    if (attachedEdge != Entity.Null)
                        updatedEdges.Add(attachedEdge);
                }
            }

            if (updatedEdges.Count > 0)
                MarkEdgesUpdatedWithNodes(updatedEdges);

            ProgressText = ModLocalization.Format("AutoTramLines.Status.PlacedStops",
                "Successfully placed {0} tram stops in {1}! ({2} pre-existing stops preserved)", placedCount, districtName, preservedCount);
            StopsOnlyStatus = ProgressText;
            PlanRevision++;
            log.Info($"Standalone Stops Generator: placed {placedCount} tram stops in '{districtName}'.");
        }

        private void ExecuteClearUnusedStops(Entity districtFilter)
        {
            string districtName = GetDistrictDisplayName(districtFilter);
            int removed = 0;
            var edgesToUpdate = new HashSet<Entity>();

            using (var stops = _existingTramStopQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < stops.Length; i++)
                {
                    Entity stopEnt = stops[i];
                    if (EntityManager.HasComponent<Game.Common.Owner>(stopEnt))
                        continue; // Preserve tram station platforms & depot bays

                    if (districtFilter != Entity.Null && !IsStopInDistrict(stopEnt, districtFilter))
                        continue;

                    bool hasActiveRoute = false;
                    if (EntityManager.HasBuffer<ConnectedRoute>(stopEnt))
                    {
                        var routes = EntityManager.GetBuffer<ConnectedRoute>(stopEnt);
                        for (int r = 0; r < routes.Length; r++)
                        {
                            Entity wp = routes[r].m_Waypoint;
                            if (wp != Entity.Null && EntityManager.Exists(wp) && !EntityManager.HasComponent<Deleted>(wp))
                            {
                                hasActiveRoute = true;
                                break;
                            }
                        }
                    }

                    if (hasActiveRoute)
                        continue;

                    if (EntityManager.HasComponent<Attached>(stopEnt))
                    {
                        Entity parent = EntityManager.GetComponentData<Attached>(stopEnt).m_Parent;
                        if (parent != Entity.Null && EntityManager.Exists(parent))
                        {
                            RemoveFromSubObjectBuffer(parent, stopEnt);
                            edgesToUpdate.Add(parent);
                        }
                    }

                    EntityManager.AddComponentData(stopEnt, default(Deleted));
                    removed++;
                }
            }

            if (edgesToUpdate.Count > 0)
                MarkEdgesUpdatedWithNodes(edgesToUpdate);

            ProgressText = ModLocalization.Format("AutoTramLines.Status.RemovedUnused",
                "Removed {0} unused trackside tram stops in {1}.", removed, districtName);
            StopsOnlyStatus = ProgressText;
            PlanRevision++;
            log.Info($"ClearUnusedStops: removed {removed} unused tram stops in '{districtName}'.");
        }

        private void ExecuteDeleteAllLinesAndStops()
        {
            int removedLines = 0;
            int removedStops = 0;
            var edgesToUpdate = new HashSet<Entity>();

            // 1. Delete all tram lines + owned waypoints/segments
            using (var lines = _existingTramRouteQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    Entity lineEnt = lines[i];
                    if (!IsTramRouteEntity(lineEnt))
                        continue;

                    if (EntityManager.HasBuffer<RouteWaypoint>(lineEnt))
                    {
                        var wps = EntityManager.GetBuffer<RouteWaypoint>(lineEnt);
                        for (int w = 0; w < wps.Length; w++)
                        {
                            Entity wp = wps[w].m_Waypoint;
                            if (wp != Entity.Null && EntityManager.Exists(wp) && !EntityManager.HasComponent<Deleted>(wp))
                                EntityManager.AddComponentData(wp, default(Deleted));
                        }
                    }

                    if (EntityManager.HasBuffer<RouteSegment>(lineEnt))
                    {
                        var segs = EntityManager.GetBuffer<RouteSegment>(lineEnt);
                        for (int s = 0; s < segs.Length; s++)
                        {
                            Entity seg = segs[s].m_Segment;
                            if (seg != Entity.Null && EntityManager.Exists(seg) && !EntityManager.HasComponent<Deleted>(seg))
                                EntityManager.AddComponentData(seg, default(Deleted));
                        }
                    }

                    EntityManager.AddComponentData(lineEnt, default(Deleted));
                    removedLines++;
                }
            }

            // 2. Delete all non-building-owned tram stops
            using (var stops = _existingTramStopQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < stops.Length; i++)
                {
                    Entity stopEnt = stops[i];
                    if (EntityManager.HasComponent<Game.Common.Owner>(stopEnt))
                        continue;

                    if (EntityManager.HasComponent<Attached>(stopEnt))
                    {
                        Entity parent = EntityManager.GetComponentData<Attached>(stopEnt).m_Parent;
                        if (parent != Entity.Null && EntityManager.Exists(parent))
                        {
                            RemoveFromSubObjectBuffer(parent, stopEnt);
                            edgesToUpdate.Add(parent);
                        }
                    }

                    EntityManager.AddComponentData(stopEnt, default(Deleted));
                    removedStops++;
                }
            }

            if (edgesToUpdate.Count > 0)
                MarkEdgesUpdatedWithNodes(edgesToUpdate);

            PlannedRoutes.Clear();
            PlanStatus = "idle";
            ProgressPercent = 0f;
            ProgressText = ModLocalization.Translate("AutoTramLines.Status.AllRemoved", "All tram lines and non-station stops removed.");
            CustomizationStatus = ProgressText;
            StopsOnlyStatus = ProgressText;
            PlanRevision++;
            log.Info($"DeleteAll: deleted {removedLines} tram line(s) and {removedStops} trackside stop(s).");
        }

        private bool IsStopInDistrict(Entity stopEntity, Entity districtEntity)
        {
            if (districtEntity == Entity.Null)
                return true;

            if (EntityManager.HasComponent<CurrentDistrict>(stopEntity) &&
                EntityManager.GetComponentData<CurrentDistrict>(stopEntity).m_District == districtEntity)
                return true;

            if (EntityManager.HasComponent<Attached>(stopEntity))
            {
                Entity parent = EntityManager.GetComponentData<Attached>(stopEntity).m_Parent;
                if (parent != Entity.Null && IsEdgeInDistrict(parent, districtEntity))
                    return true;
            }

            if (EntityManager.HasComponent<Game.Objects.Transform>(stopEntity))
            {
                if (IsPointInDistrict(districtEntity, EntityManager.GetComponentData<Game.Objects.Transform>(stopEntity).m_Position))
                    return true;
            }

            return false;
        }

        private void RemoveFromSubObjectBuffer(Entity parentEdge, Entity stopEnt)
        {
            if (!EntityManager.HasBuffer<Game.Objects.SubObject>(parentEdge))
                return;

            var buf = EntityManager.GetBuffer<Game.Objects.SubObject>(parentEdge);
            for (int i = buf.Length - 1; i >= 0; i--)
            {
                if (buf[i].m_SubObject == stopEnt)
                    buf.RemoveAt(i);
            }
        }
    }
}
