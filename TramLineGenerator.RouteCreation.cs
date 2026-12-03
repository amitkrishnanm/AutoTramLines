using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Rendering;
using Game.Routes;
using Game.Tools;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Color = UnityEngine.Color;
using Color32 = UnityEngine.Color32;

namespace AutoTramLines
{
    public partial class TramLineGenerator
    {
        private bool TryFindTramLinePrefab(out Entity tramLinePrefabEntity, out RouteData routeData)
        {
            tramLinePrefabEntity = Entity.Null;
            routeData = default;

            if (_tramLinePrefabQuery.IsEmptyIgnoreFilter)
                return false;

            using var entities = _tramLinePrefabQuery.ToEntityArray(Allocator.Temp);
            using var routeDatas = _tramLinePrefabQuery.ToComponentDataArray<RouteData>(Allocator.Temp);
            using var lineDatas = _tramLinePrefabQuery.ToComponentDataArray<TransportLineData>(Allocator.Temp);

            for (int i = 0; i < entities.Length; i++)
            {
                if (lineDatas[i].m_TransportType == TransportType.Tram && lineDatas[i].m_PassengerTransport)
                {
                    tramLinePrefabEntity = entities[i];
                    routeData = routeDatas[i];
                    return true;
                }
            }

            return false;
        }

        private int GetNextAvailableLineNumber()
        {
            int highest = 0;
            using var lines = _existingTramRouteQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < lines.Length; i++)
            {
                Entity lineEnt = lines[i];
                if (!IsTramRouteEntity(lineEnt))
                    continue;

                if (EntityManager.HasComponent<RouteNumber>(lineEnt))
                {
                    int num = EntityManager.GetComponentData<RouteNumber>(lineEnt).m_Number;
                    if (num > highest)
                        highest = num;
                }
            }

            for (int r = 0; r < PlannedRoutes.Count; r++)
            {
                if (PlannedRoutes[r].RouteNumber > highest)
                    highest = PlannedRoutes[r].RouteNumber;
            }

            return highest + 1;
        }

        private void StartBuildPlan()
        {
            if (PlannedRoutes.Count == 0)
            {
                PlanStatus = "idle";
                ProgressText = ModLocalization.Translate("AutoTramLines.Status.NoPlanToBuild", "No active tram plan to build.");
                return;
            }

            if (!TryFindTramLinePrefab(out _, out _))
            {
                PlanStatus = "ready";
                ProgressText = ModLocalization.Translate("AutoTramLines.Status.ErrNoLinePrefab", "Error: Tram line prefab not found.");
                return;
            }

            if (!FindTramStopPrefabs(out _, out _))
            {
                PlanStatus = "ready";
                ProgressText = ModLocalization.Translate("AutoTramLines.Status.ErrNoStopPrefab", "Error: No valid tram stop prefabs found.");
                return;
            }

            _builtStopEntitiesById.Clear();
            _createdRouteEntities.Clear();
            _pendingStopCursor = 0;
            _pendingRouteCursor = 0;
            _stageWaitFrames = 0;
            _verifyPass = 0;
            _verifyPendingWaitPasses = 0;

            PlanStatus = "building";
            ProgressText = ModLocalization.Translate("AutoTramLines.Status.BuildingSelected", "Placing tram stops and building selected tram lines...");
            ProgressPercent = 0.05f;
            _stage = GenerationStage.InstantiatingStops;
            PlanRevision++;
        }

        private void AdvanceBuildPipeline()
        {
            switch (_stage)
            {
                case GenerationStage.InstantiatingStops:
                    StepInstantiateStops();
                    break;
                case GenerationStage.WaitingForStopIndexing:
                    if (++_stageWaitFrames >= 2)
                    {
                        _stageWaitFrames = 0;
                        _pendingRouteCursor = 0;
                        _stage = GenerationStage.InstantiatingRoutes;
                        ProgressText = ModLocalization.Translate("AutoTramLines.Status.Indexing", "Indexing tram stops and track lanes...");
                    }
                    break;
                case GenerationStage.InstantiatingRoutes:
                    StepInstantiateRoutes();
                    break;
                case GenerationStage.SettlingRoutes:
                    StepVerifyAndSettleRoutes();
                    break;
            }
        }

        private void StepInstantiateStops()
        {
            // Flatten distinct unique enabled stops across enabled routes
            var uniqueStopsToBuild = new List<PlannedStopData>();
            var seenStopIds = new HashSet<string>();

            for (int r = 0; r < PlannedRoutes.Count; r++)
            {
                var route = PlannedRoutes[r];
                if (!route.Enabled)
                    continue;

                for (int s = 0; s < route.Stops.Count; s++)
                {
                    var st = route.Stops[s];
                    if (!st.Enabled || seenStopIds.Contains(st.StopId))
                        continue;

                    seenStopIds.Add(st.StopId);
                    if (st.IsExisting && st.ExistingStopEntityIndex > 0)
                    {
                        Entity existingEnt = ResolveStopEntityByIndex(st.ExistingStopEntityIndex);
                        if (existingEnt != Entity.Null)
                        {
                            _builtStopEntitiesById[st.StopId] = existingEnt;
                            continue;
                        }
                    }

                    if (!_builtStopEntitiesById.ContainsKey(st.StopId))
                        uniqueStopsToBuild.Add(st);
                }
            }

            if (uniqueStopsToBuild.Count == 0 || _pendingStopCursor >= uniqueStopsToBuild.Count)
            {
                _stage = GenerationStage.WaitingForStopIndexing;
                _stageWaitFrames = 0;
                return;
            }

            int batchEnd = math.min(uniqueStopsToBuild.Count, _pendingStopCursor + 20);
            var edgesToMarkUpdated = new HashSet<Entity>();

            for (int i = _pendingStopCursor; i < batchEnd; i++)
            {
                var st = uniqueStopsToBuild[i];
                if (TryBuildPlannedTramStop(st, out Entity stopEnt, out Entity attachedEdge))
                {
                    _builtStopEntitiesById[st.StopId] = stopEnt;
                    if (attachedEdge != Entity.Null)
                        edgesToMarkUpdated.Add(attachedEdge);
                }
            }

            if (edgesToMarkUpdated.Count > 0)
                MarkEdgesUpdatedWithNodes(edgesToMarkUpdated);

            _pendingStopCursor = batchEnd;
            int total = math.max(1, uniqueStopsToBuild.Count);
            int pct = (int)math.round((_pendingStopCursor / (float)total) * 100f);
            ProgressPercent = 0.05f + 0.45f * (_pendingStopCursor / (float)total);
            ProgressText = ModLocalization.Format("AutoTramLines.Status.CreatingStop",
                "Creating tram stop {0} / {1} ({2}%)...", _pendingStopCursor, total, pct);

            if (_pendingStopCursor >= uniqueStopsToBuild.Count)
            {
                _stage = GenerationStage.WaitingForStopIndexing;
                _stageWaitFrames = 0;
            }
        }

        private void StepInstantiateRoutes()
        {
            if (!TryFindTramLinePrefab(out Entity linePrefabEnt, out RouteData routeData))
            {
                _stage = GenerationStage.Idle;
                PlanStatus = "ready";
                ProgressText = ModLocalization.Translate("AutoTramLines.Status.ErrNoLinePrefab", "Error: Tram line prefab not found.");
                return;
            }

            var enabledRoutes = new List<PlannedRoute>();
            for (int r = 0; r < PlannedRoutes.Count; r++)
            {
                if (PlannedRoutes[r].Enabled)
                    enabledRoutes.Add(PlannedRoutes[r]);
            }

            if (enabledRoutes.Count == 0 || _pendingRouteCursor >= enabledRoutes.Count)
            {
                _stage = GenerationStage.SettlingRoutes;
                _stageWaitFrames = 0;
                _verifyPass = 0;
                _verifyPendingWaitPasses = 0;
                ProgressText = ModLocalization.Translate("AutoTramLines.Status.Verifying", "Verifying tram route pathfinding and track connections...");
                return;
            }

            int batchEnd = math.min(enabledRoutes.Count, _pendingRouteCursor + 4);
            for (int i = _pendingRouteCursor; i < batchEnd; i++)
            {
                var planned = enabledRoutes[i];
                if (CreateTramRouteEntity(planned, linePrefabEnt, routeData, out Entity createdRoute))
                {
                    _createdRouteEntities.Add(createdRoute);
                }
            }

            _pendingRouteCursor = batchEnd;
            int total = math.max(1, enabledRoutes.Count);
            int pct = (int)math.round((_pendingRouteCursor / (float)total) * 100f);
            ProgressPercent = 0.50f + 0.35f * (_pendingRouteCursor / (float)total);
            ProgressText = ModLocalization.Format("AutoTramLines.Status.BuildingLine",
                "Building tram line {0} / {1} ({2}%)...", _pendingRouteCursor, total, pct);

            if (_pendingRouteCursor >= enabledRoutes.Count)
            {
                _stage = GenerationStage.SettlingRoutes;
                _stageWaitFrames = 0;
                _verifyPass = 0;
                _verifyPendingWaitPasses = 0;
            }
        }

        private bool CreateTramRouteEntity(PlannedRoute planned, Entity tramLinePrefabEntity, RouteData routeData, out Entity routeEntity)
        {
            routeEntity = Entity.Null;

            // Collect ordered distinct stop entities for enabled stops
            var stopEntities = new List<Entity>(planned.Stops.Count);
            var stopPositions = new List<float3>(planned.Stops.Count);

            for (int i = 0; i < planned.Stops.Count; i++)
            {
                var st = planned.Stops[i];
                if (!st.Enabled)
                    continue;

                Entity stopEnt = Entity.Null;
                if (_builtStopEntitiesById.TryGetValue(st.StopId, out var built))
                    stopEnt = built;
                else if (st.IsExisting && st.ExistingStopEntityIndex > 0)
                    stopEnt = ResolveStopEntityByIndex(st.ExistingStopEntityIndex);

                if (stopEnt == Entity.Null || !EntityManager.Exists(stopEnt) || EntityManager.HasComponent<Deleted>(stopEnt))
                    continue;

                if (stopEntities.Count > 0 && stopEntities[stopEntities.Count - 1] == stopEnt)
                    continue;

                stopEntities.Add(stopEnt);
                float3 pos = EntityManager.HasComponent<Game.Objects.Transform>(stopEnt)
                    ? EntityManager.GetComponentData<Game.Objects.Transform>(stopEnt).m_Position
                    : st.Position;
                stopPositions.Add(pos);
            }

            if (stopEntities.Count > 1 && stopEntities[0] == stopEntities[stopEntities.Count - 1])
            {
                stopEntities.RemoveAt(stopEntities.Count - 1);
                stopPositions.RemoveAt(stopPositions.Count - 1);
            }

            if (stopEntities.Count < 2)
            {
                log.Warn($"CreateTramRoute '{planned.Name}' skipped: fewer than 2 resolved stops ({stopEntities.Count}).");
                return false;
            }

            routeEntity = EntityManager.CreateEntity(routeData.m_RouteArchetype);

            EntityManager.SetComponentData(routeEntity, new PrefabRef(tramLinePrefabEntity));
            EntityManager.SetComponentData(routeEntity, new Route { m_Flags = RouteFlags.Complete });

            if (EntityManager.HasComponent<TransportLineData>(tramLinePrefabEntity))
            {
                var transportLineData = EntityManager.GetComponentData<TransportLineData>(tramLinePrefabEntity);
                EntityManager.SetComponentData(routeEntity, new Game.Routes.TransportLine(transportLineData));
            }
            else
            {
                EntityManager.SetComponentData(routeEntity, new Game.Routes.TransportLine());
            }

            EntityManager.SetComponentData(routeEntity, new RouteNumber { m_Number = planned.RouteNumber });
            EntityManager.SetComponentData(routeEntity, new Game.Routes.Color(new Color32(planned.ColorR, planned.ColorG, planned.ColorB, 255)));
            EntityManager.SetComponentData(routeEntity, new RouteBufferIndex { m_Index = -1 });

            if (!string.IsNullOrWhiteSpace(planned.Name))
            {
                QueueCustomName(routeEntity, planned.Name);
            }

            var waypointEntities = new List<Entity>(stopEntities.Count);
            for (int i = 0; i < stopEntities.Count; i++)
            {
                Entity stopEnt = stopEntities[i];
                Entity wpEntity = EntityManager.CreateEntity(routeData.m_ConnectedArchetype);
                EntityManager.SetComponentData(wpEntity, new Connected(stopEnt));

                if (!EntityManager.HasBuffer<ConnectedRoute>(stopEnt))
                    EntityManager.AddBuffer<ConnectedRoute>(stopEnt);

                EntityManager.SetComponentData(wpEntity, new Position(stopPositions[i]));
                EntityManager.SetComponentData(wpEntity, new PrefabRef(tramLinePrefabEntity));
                EntityManager.SetComponentData(wpEntity, new Waypoint(waypointEntities.Count));
                EntityManager.SetComponentData(wpEntity, new Game.Common.Owner(routeEntity));

                if (!EntityManager.HasComponent<Created>(wpEntity))
                    EntityManager.AddComponentData(wpEntity, default(Created));
                if (!EntityManager.HasComponent<Updated>(wpEntity))
                    EntityManager.AddComponentData(wpEntity, default(Updated));

                waypointEntities.Add(wpEntity);
            }

            var segmentEntities = new List<Entity>(waypointEntities.Count);
            for (int i = 0; i < waypointEntities.Count; i++)
            {
                Entity segEntity = EntityManager.CreateEntity(routeData.m_SegmentArchetype);
                EntityManager.SetComponentData(segEntity, new PrefabRef(tramLinePrefabEntity));
                EntityManager.SetComponentData(segEntity, new Game.Routes.Segment(i));
                EntityManager.SetComponentData(segEntity, new Game.Common.Owner(routeEntity));

                if (EntityManager.HasComponent<PathTargets>(segEntity))
                    EntityManager.SetComponentData(segEntity, new PathTargets());

                if (!EntityManager.HasBuffer<CurveElement>(segEntity))
                    EntityManager.AddBuffer<CurveElement>(segEntity);
                if (!EntityManager.HasBuffer<PathElement>(segEntity))
                    EntityManager.AddBuffer<PathElement>(segEntity);

                if (!EntityManager.HasComponent<Created>(segEntity))
                    EntityManager.AddComponentData(segEntity, default(Created));
                if (!EntityManager.HasComponent<Updated>(segEntity))
                    EntityManager.AddComponentData(segEntity, default(Updated));

                segmentEntities.Add(segEntity);
            }

            var waypointsBuffer = EntityManager.GetBuffer<RouteWaypoint>(routeEntity);
            for (int i = 0; i < waypointEntities.Count; i++)
                waypointsBuffer.Add(new RouteWaypoint(waypointEntities[i]));

            var segmentsBuffer = EntityManager.GetBuffer<RouteSegment>(routeEntity);
            for (int i = 0; i < segmentEntities.Count; i++)
                segmentsBuffer.Add(new RouteSegment(segmentEntities[i]));

            if (!EntityManager.HasComponent<Created>(routeEntity))
                EntityManager.AddComponentData(routeEntity, default(Created));
            if (!EntityManager.HasComponent<Updated>(routeEntity))
                EntityManager.AddComponentData(routeEntity, default(Updated));
            if (!EntityManager.HasComponent<BatchesUpdated>(routeEntity))
                EntityManager.AddComponentData(routeEntity, default(BatchesUpdated));

            ApplyConfiguredDefaultsToNewRoute(routeEntity);
            return true;
        }

        private int _verifyPendingWaitPasses;

        private static bool IsSegmentPathFailed(in PathInformation info)
        {
            return (info.m_State & PathFlags.Pending) == 0
                && (info.m_Distance < 0f || (info.m_State & (PathFlags.Failed | PathFlags.Obsolete | PathFlags.Stuck)) != 0);
        }

        private void StepVerifyAndSettleRoutes()
        {
            if (++_stageWaitFrames < 8)
            {
                ProgressPercent = math.min(0.95f, ProgressPercent + 0.01f);
                return;
            }
            _stageWaitFrames = 0;

            int pendingSegments = 0;
            int failedSegments = 0;
            int failedRoutes = 0;
            var failureSummaries = new List<string>();

            for (int r = 0; r < _createdRouteEntities.Count; r++)
            {
                Entity routeEnt = _createdRouteEntities[r];
                if (routeEnt == Entity.Null || !EntityManager.Exists(routeEnt) || EntityManager.HasComponent<Deleted>(routeEnt))
                    continue;

                if (!EntityManager.HasBuffer<RouteSegment>(routeEnt))
                    continue;

                bool routeHasFailure = false;
                var segs = EntityManager.GetBuffer<RouteSegment>(routeEnt);
                for (int s = 0; s < segs.Length; s++)
                {
                    Entity segEnt = segs[s].m_Segment;
                    if (segEnt == Entity.Null || !EntityManager.Exists(segEnt))
                        continue;

                    if (EntityManager.HasComponent<PathInformation>(segEnt))
                    {
                        var info = EntityManager.GetComponentData<PathInformation>(segEnt);
                        if ((info.m_State & PathFlags.Pending) != 0)
                        {
                            pendingSegments++;
                        }
                        else if (IsSegmentPathFailed(in info))
                        {
                            routeHasFailure = true;
                            failedSegments++;
                            failureSummaries.Add($"route#{routeEnt.Index} seg[{s}] dist={info.m_Distance:F1} state={info.m_State}");
                        }
                    }
                }

                if (routeHasFailure)
                {
                    failedRoutes++;
                    if (_verifyPass < 3)
                    {
                        RefreshRoutePathfinding(routeEnt, onlyBrokenSegments: true);
                    }
                }
            }

            if (failedRoutes > 0 && _verifyPass < 3)
            {
                _verifyPass++;
                ProgressText = ModLocalization.Format("AutoTramLines.Status.ResolvingPathfinding",
                    "Resolving tram pathfinding (pass {0}/3, {1} segments remaining)...", _verifyPass, pendingSegments + failedSegments);
                return;
            }

            if (pendingSegments > 0 && _verifyPendingWaitPasses < 10)
            {
                _verifyPendingWaitPasses++;
                ProgressText = ModLocalization.Format("AutoTramLines.Status.ResolvingPathfinding",
                    "Resolving tram pathfinding (pass {0}/3, {1} segments remaining)...", math.max(1, _verifyPass), pendingSegments);
                return;
            }

            int builtLines = _createdRouteEntities.Count;
            int servedStops = _builtStopEntitiesById.Count;

            PlannedRoutes.Clear();
            _stage = GenerationStage.Idle;
            PlanStatus = "done";
            ProgressPercent = 1.0f;

            if (failedRoutes > 0)
            {
                ProgressText = $"Built {builtLines} tram lines ({servedStops} stops), {failedRoutes} line(s) have unreachable segment(s) — check log.";
                for (int i = 0; i < failureSummaries.Count; i++)
                    log.Warn($"Tram pathfinding warning: {failureSummaries[i]}");
                LogAllFailingRouteDetails();
            }
            else
            {
                ProgressText = ModLocalization.Format("AutoTramLines.Status.BuiltLines",
                    "Successfully built {0} tram lines serving {1} stops!", builtLines, servedStops);
            }

            RefreshDiagnosticsInternal();
            log.Info($"Tram build pipeline finished: {builtLines} tram lines created serving {servedStops} stops ({failedRoutes} lines with warnings, {pendingSegments} still pending).");
        }

        private void LogAllFailingRouteDetails()
        {
            int logged = 0;
            bool loggedPass = false;
            for (int r = 0; r < _createdRouteEntities.Count && logged < 15; r++)
            {
                Entity routeEnt = _createdRouteEntities[r];
                if (routeEnt == Entity.Null || !EntityManager.Exists(routeEnt) || EntityManager.HasComponent<Deleted>(routeEnt))
                    continue;
                if (!EntityManager.HasBuffer<RouteSegment>(routeEnt) || !EntityManager.HasBuffer<RouteWaypoint>(routeEnt))
                    continue;

                var segs = EntityManager.GetBuffer<RouteSegment>(routeEnt);
                var wps = EntityManager.GetBuffer<RouteWaypoint>(routeEnt);
                if (wps.Length == 0)
                    continue;

                for (int s = 0; s < segs.Length && logged < 15; s++)
                {
                    Entity segEnt = segs[s].m_Segment;
                    if (segEnt == Entity.Null || !EntityManager.Exists(segEnt) || !EntityManager.HasComponent<PathInformation>(segEnt))
                        continue;

                    var pi = EntityManager.GetComponentData<PathInformation>(segEnt);
                    bool failed = IsSegmentPathFailed(in pi);
                    if (!failed)
                    {
                        if (!loggedPass && pi.m_Distance > 0f && EntityManager.HasComponent<PathTargets>(segEnt))
                        {
                            loggedPass = true;
                            Entity pWpA = wps[s % wps.Length].m_Waypoint;
                            Entity pWpB = wps[(s + 1) % wps.Length].m_Waypoint;
                            var ppt = EntityManager.GetComponentData<PathTargets>(segEnt);
                            int pPeLen = EntityManager.HasBuffer<PathElement>(segEnt) ? EntityManager.GetBuffer<PathElement>(segEnt).Length : -1;
                            log.Info($"[PassDiag#1] route={routeEnt} seg[{s}]={segEnt} PathInfo=(dist={pi.m_Distance:F2},state={pi.m_State}) PathTargets=(start={ppt.m_StartLane},end={ppt.m_EndLane},curve={ppt.m_CurvePositions}) pathElems={pPeLen}");
                            log.Info($"[PassDiag#1]   StartEndpoint: {FormatWaypointDiag(pWpA, isDeparture: true)}");
                            log.Info($"[PassDiag#1]   EndEndpoint:   {FormatWaypointDiag(pWpB, isDeparture: false)}");
                            LogScannerPathBetweenLanes("PassDiag#1", ppt.m_StartLane, ppt.m_EndLane);
                        }
                        continue;
                    }

                    logged++;
                    Entity wpA = wps[s % wps.Length].m_Waypoint;
                    Entity wpB = wps[(s + 1) % wps.Length].m_Waypoint;

                    Entity startLane = Entity.Null;
                    Entity endLane = Entity.Null;
                    string ptStr = "none";
                    if (EntityManager.HasComponent<PathTargets>(segEnt))
                    {
                        var pt = EntityManager.GetComponentData<PathTargets>(segEnt);
                        startLane = pt.m_StartLane;
                        endLane = pt.m_EndLane;
                        ptStr = $"start={pt.m_StartLane},end={pt.m_EndLane},curve={pt.m_CurvePositions},readyA={pt.m_ReadyStartPosition},readyB={pt.m_ReadyEndPosition}";
                    }
                    int peLen = EntityManager.HasBuffer<PathElement>(segEnt) ? EntityManager.GetBuffer<PathElement>(segEnt).Length : -1;
                    log.Warn($"[FailDiag#{logged}] route={routeEnt} seg[{s}]={segEnt} PathInfo=(dist={pi.m_Distance:F2},state={pi.m_State},orig={pi.m_Origin},dest={pi.m_Destination}) PathTargets=({ptStr}) pathElems={peLen}");
                    log.Warn($"[FailDiag#{logged}]   StartEndpoint: {FormatWaypointDiag(wpA, isDeparture: true)}");
                    log.Warn($"[FailDiag#{logged}]   EndEndpoint:   {FormatWaypointDiag(wpB, isDeparture: false)}");
                    if (logged <= 3)
                        LogScannerPathBetweenLanes($"FailDiag#{logged}", startLane, endLane);
                }
            }
        }

        private static string FormatPN(PathNode pn)
        {
            return $"{pn.GetOwnerIndex()}:{pn.GetLaneIndex()}:{pn.GetCurvePos():F3}{(pn.IsSecondary() ? ":S" : "")}";
        }

        private void LogScannerPathBetweenLanes(string tag, Entity startLane, Entity endLane)
        {
            var startStates = new List<int>();
            var goalStates = new HashSet<int>();
            for (int i = 0; i < _scanner.LaneStates.Count; i++)
            {
                if (_scanner.LaneStates[i].LaneEntity == startLane)
                    startStates.Add(i);
                if (_scanner.LaneStates[i].LaneEntity == endLane)
                    goalStates.Add(i);
            }

            if (startStates.Count == 0 || goalStates.Count == 0)
            {
                log.Warn($"[{tag}]   GraphTrace: startStates={startStates.Count}, goalStates={goalStates.Count}");
                return;
            }

            var parent = new Dictionary<int, int>();
            var q = new Queue<int>();
            for (int i = 0; i < startStates.Count; i++)
            {
                parent[startStates[i]] = -1;
                q.Enqueue(startStates[i]);
            }

            int foundGoal = -1;
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                if (goalStates.Contains(cur))
                {
                    foundGoal = cur;
                    break;
                }
                var outs = _scanner.LaneStates[cur].Outgoing;
                for (int o = 0; o < outs.Count; o++)
                {
                    int nxt = outs[o].TargetStateId;
                    if (!parent.ContainsKey(nxt))
                    {
                        parent[nxt] = cur;
                        q.Enqueue(nxt);
                    }
                }
            }

            if (foundGoal < 0)
            {
                log.Warn($"[{tag}]   GraphTrace: NO path in _scanner between {startLane} and {endLane}!");
                return;
            }

            var chain = new List<int>();
            for (int cur = foundGoal; cur >= 0; cur = parent[cur])
                chain.Add(cur);
            chain.Reverse();

            var pqs = World.GetExistingSystemManaged<PathfindQueueSystem>();
            UnsafePathfindData pfd = default;
            bool hasPfd = false;
            if (pqs != null && (tag == "FailDiag#1" || tag == "PassDiag#1"))
            {
                var npd = pqs.GetDataContainer(out var pfdDeps);
                pfdDeps.Complete();
                if (npd.IsCreated)
                {
                    pfd = npd.GetReadOnlyData();
                    hasPfd = true;
                }
            }

            log.Warn($"[{tag}]   GraphTrace ({chain.Count} states):");
            for (int k = 0; k < chain.Count; k++)
            {
                var st = _scanner.LaneStates[chain[k]];
                string carStr = EntityManager.HasComponent<Game.Net.CarLane>(st.LaneEntity)
                    ? $",CarFlags={EntityManager.GetComponentData<Game.Net.CarLane>(st.LaneEntity).m_Flags}"
                    : "";
                string tlStr = EntityManager.HasComponent<Game.Net.TrackLane>(st.LaneEntity)
                    ? $",TrkFlags={EntityManager.GetComponentData<Game.Net.TrackLane>(st.LaneEntity).m_Flags}"
                    : "";
                string lnRaw = EntityManager.HasComponent<Game.Net.Lane>(st.LaneEntity)
                    ? $"({FormatPN(EntityManager.GetComponentData<Game.Net.Lane>(st.LaneEntity).m_StartNode)}->{FormatPN(EntityManager.GetComponentData<Game.Net.Lane>(st.LaneEntity).m_EndNode)})"
                    : "";
                bool isLaneSlave = EntityManager.HasComponent<SlaveLane>(st.LaneEntity);
                bool isLaneMaster = EntityManager.HasComponent<MasterLane>(st.LaneEntity);
                string edgeName = GetPrefabName(EntityManager.HasComponent<PrefabRef>(st.EdgeEntity) ? EntityManager.GetComponentData<PrefabRef>(st.EdgeEntity).m_Prefab : Entity.Null);
                string pfdInfo = hasPfd ? $" {FormatLivePfd(ref pfd, st.LaneEntity)}" : "";
                log.Warn($"[{tag}]     [{k}] st#{st.StateId} edge={st.EdgeEntity}({edgeName}) lane={st.LaneEntity} slave={isLaneSlave} master={isLaneMaster} fwd={st.IsForwardAlongEdge} 2w={st.IsTwoway} rev2w={st.IsReverseOnTwoway} entry={FormatPN(st.EntryNodeKey)} exit={FormatPN(st.ExitNodeKey)}{lnRaw}{tlStr}{carStr}{pfdInfo}");

                if ((tag == "FailDiag#1" || tag == "PassDiag#1") && EntityManager.HasBuffer<Game.Net.SubLane>(st.EdgeEntity))
                {
                    var eSubs = EntityManager.GetBuffer<Game.Net.SubLane>(st.EdgeEntity);
                    for (int es = 0; es < eSubs.Length; es++)
                    {
                        var sl = eSubs[es];
                        if ((sl.m_PathMethods & (PathMethod.Track | PathMethod.Road)) == 0)
                            continue;
                        var el = EntityManager.GetComponentData<Game.Net.Lane>(sl.m_SubLane);
                        bool em = EntityManager.HasComponent<MasterLane>(sl.m_SubLane);
                        bool esl = EntityManager.HasComponent<SlaveLane>(sl.m_SubLane);
                        bool et = EntityManager.HasComponent<Game.Net.TrackLane>(sl.m_SubLane);
                        bool ec = EntityManager.HasComponent<Game.Net.CarLane>(sl.m_SubLane);
                        log.Warn($"[{tag}]       edgeSub[{es}]={sl.m_SubLane} meth={sl.m_PathMethods} s={FormatPN(el.m_StartNode)} e={FormatPN(el.m_EndNode)} M={em} S={esl} T={et} C={ec}");
                    }
                }

                if (k + 1 < chain.Count)
                {
                    var nxtSt = _scanner.LaneStates[chain[k + 1]];
                    var edgeA = EntityManager.GetComponentData<Game.Net.Edge>(st.EdgeEntity);
                    var edgeB = EntityManager.GetComponentData<Game.Net.Edge>(nxtSt.EdgeEntity);
                    Entity sharedNode = Entity.Null;
                    if (edgeA.m_Start == edgeB.m_Start || edgeA.m_Start == edgeB.m_End) sharedNode = edgeA.m_Start;
                    else if (edgeA.m_End == edgeB.m_Start || edgeA.m_End == edgeB.m_End) sharedNode = edgeA.m_End;

                    if (sharedNode != Entity.Null && EntityManager.HasBuffer<Game.Net.SubLane>(sharedNode))
                    {
                        var nodeLanes = EntityManager.GetBuffer<Game.Net.SubLane>(sharedNode);
                        for (int nl = 0; nl < nodeLanes.Length; nl++)
                        {
                            var nsl = nodeLanes[nl];
                            Entity sub = nsl.m_SubLane;
                            if ((nsl.m_PathMethods & (PathMethod.Track | PathMethod.Road)) == 0 &&
                                !EntityManager.HasComponent<Game.Net.TrackLane>(sub) &&
                                !EntityManager.HasComponent<Game.Net.ConnectionLane>(sub))
                                continue;
                            var l = EntityManager.GetComponentData<Game.Net.Lane>(sub);
                            string subCar = EntityManager.HasComponent<Game.Net.CarLane>(sub)
                                ? $",Car={EntityManager.GetComponentData<Game.Net.CarLane>(sub).m_Flags}"
                                : "";
                            string subTrk = EntityManager.HasComponent<Game.Net.TrackLane>(sub)
                                ? $"Trk={EntityManager.GetComponentData<Game.Net.TrackLane>(sub).m_Flags}"
                                : (EntityManager.HasComponent<Game.Net.ConnectionLane>(sub)
                                    ? $"Conn={EntityManager.GetComponentData<Game.Net.ConnectionLane>(sub).m_Flags}"
                                    : "NoTrkConn");
                            bool isM = EntityManager.HasComponent<MasterLane>(sub);
                            bool isS = EntityManager.HasComponent<SlaveLane>(sub);
                            string subPfd = hasPfd ? $" {FormatLivePfd(ref pfd, sub)}" : "";
                            log.Warn($"[{tag}]       node {sharedNode} sub[{nl}]={sub} meth={nsl.m_PathMethods} s={FormatPN(l.m_StartNode)} e={FormatPN(l.m_EndNode)} {subTrk}{subCar} M={isM} S={isS}{subPfd}");
                        }
                    }
                }
            }
        }

        private string FormatLivePfd(ref UnsafePathfindData pfd, Entity lane)
        {
            if (!pfd.GetEdge(lane, out var eid))
                return "PFD=MISSING";

            ref var pe = ref pfd.m_Edges.ElementAt(eid.m_Index);
            string sPn = (pe.m_StartID.m_Index >= 0 && pfd.m_PathNodes.TryGetValue(pe.m_StartID, out var spn)) ? FormatPN(spn) : $"id:{pe.m_StartID.m_Index}";
            string mPn = (pe.m_MiddleID.m_Index >= 0 && pfd.m_PathNodes.TryGetValue(pe.m_MiddleID, out var mpn)) ? FormatPN(mpn) : $"id:{pe.m_MiddleID.m_Index}";
            string ePn = (pe.m_EndID.m_Index >= 0 && pfd.m_PathNodes.TryGetValue(pe.m_EndID, out var epn)) ? FormatPN(epn) : $"id:{pe.m_EndID.m_Index}";
            int endOut = pe.m_EndID.m_Index >= 0 ? pfd.GetConnectionCount(pe.m_EndID) : -1;
            return $"PFD=(eid={eid.m_Index},s={sPn},m={mPn},e={ePn},endOut={endOut},meth={pe.m_Specification.m_Methods},flags={pe.m_Specification.m_Flags},acc={pe.m_Specification.m_AccessRequirement},rules={pe.m_Specification.m_Rules})";
        }

        private string FormatWaypointDiag(Entity wp, bool isDeparture)
        {
            if (wp == Entity.Null || !EntityManager.Exists(wp))
                return "wp=null";

            string posStr = EntityManager.HasComponent<Position>(wp)
                ? EntityManager.GetComponentData<Position>(wp).m_Position.ToString()
                : "none";

            Entity laneEnt = Entity.Null;
            string rlStr = "none";
            if (EntityManager.HasComponent<RouteLane>(wp))
            {
                var rl = EntityManager.GetComponentData<RouteLane>(wp);
                laneEnt = isDeparture ? rl.m_EndLane : rl.m_StartLane;
                rlStr = $"{rl.m_StartLane}({rl.m_StartCurvePos:F2})->{rl.m_EndLane}({rl.m_EndCurvePos:F2})";
            }

            string alStr = "none";
            if (EntityManager.HasComponent<AccessLane>(wp))
            {
                var al = EntityManager.GetComponentData<AccessLane>(wp);
                alStr = $"{al.m_Lane}({al.m_CurvePos:F2})";
            }

            Entity stopEnt = Entity.Null;
            string stopStr = "none";
            if (EntityManager.HasComponent<Connected>(wp))
            {
                stopEnt = EntityManager.GetComponentData<Connected>(wp).m_Connected;
                if (stopEnt != Entity.Null && EntityManager.Exists(stopEnt))
                {
                    Entity stopPrefab = EntityManager.HasComponent<PrefabRef>(stopEnt)
                        ? EntityManager.GetComponentData<PrefabRef>(stopEnt).m_Prefab
                        : Entity.Null;
                    string stopPrefabName = GetPrefabName(stopPrefab);
                    string trStr = EntityManager.HasComponent<Game.Objects.Transform>(stopEnt)
                        ? EntityManager.GetComponentData<Game.Objects.Transform>(stopEnt).m_Position.ToString()
                        : "none";
                    string attStr = EntityManager.HasComponent<Attached>(stopEnt)
                        ? $"{EntityManager.GetComponentData<Attached>(stopEnt).m_Parent}@{EntityManager.GetComponentData<Attached>(stopEnt).m_CurvePosition:F2}"
                        : "detached";
                    stopStr = $"{stopEnt}({stopPrefabName}) pos={trStr} att={attStr}";
                }
            }

            string laneDiag = "lane=null";
            if (laneEnt != Entity.Null && EntityManager.Exists(laneEnt))
            {
                Entity laneOwner = EntityManager.HasComponent<Game.Common.Owner>(laneEnt)
                    ? EntityManager.GetComponentData<Game.Common.Owner>(laneEnt).m_Owner
                    : Entity.Null;
                string tlStr = EntityManager.HasComponent<Game.Net.TrackLane>(laneEnt)
                    ? $"flags={EntityManager.GetComponentData<Game.Net.TrackLane>(laneEnt).m_Flags},restr={EntityManager.GetComponentData<Game.Net.TrackLane>(laneEnt).m_AccessRestriction}"
                    : (EntityManager.HasComponent<Game.Net.ConnectionLane>(laneEnt) ? "ConnectionLane" : "noTrackLane");
                string scanStr = "unscanned";
                for (int i = 0; i < _scanner.LaneStates.Count; i++)
                {
                    var st = _scanner.LaneStates[i];
                    if (st.LaneEntity == laneEnt)
                    {
                        scanStr = $"st#{st.StateId}(edge={st.EdgeEntity},fwd={st.IsForwardAlongEdge},rev2w={st.IsReverseOnTwoway},2w={st.IsTwoway},bldg={st.IsBuildingOwned},restr={st.IsRestrictedTrack},out={st.Outgoing.Count})";
                        break;
                    }
                }
                laneDiag = $"lane={laneEnt}(owner={laneOwner},{tlStr},{scanStr})";
            }

            return $"wp={wp} pos={posStr} RouteLane=({rlStr}) Access=({alStr}) Target=({laneDiag}) Stop=({stopStr})";
        }

        private void RefreshRoutePathfinding(Entity routeEntity, bool onlyBrokenSegments = false)
        {
            var segEntities = new List<Entity>();
            var waypointsToRefresh = new HashSet<int>();
            int wpCount = EntityManager.HasBuffer<RouteWaypoint>(routeEntity)
                ? EntityManager.GetBuffer<RouteWaypoint>(routeEntity).Length
                : 0;

            if (EntityManager.HasBuffer<RouteSegment>(routeEntity))
            {
                var segs = EntityManager.GetBuffer<RouteSegment>(routeEntity);
                for (int s = 0; s < segs.Length; s++)
                {
                    Entity seg = segs[s].m_Segment;
                    if (seg == Entity.Null || !EntityManager.Exists(seg))
                        continue;

                    bool refreshThis = !onlyBrokenSegments;
                    if (!refreshThis && EntityManager.HasComponent<PathInformation>(seg))
                    {
                        var info = EntityManager.GetComponentData<PathInformation>(seg);
                        refreshThis = IsSegmentPathFailed(in info);
                    }

                    if (!refreshThis)
                        continue;

                    segEntities.Add(seg);
                    if (wpCount > 0)
                    {
                        waypointsToRefresh.Add(s % wpCount);
                        waypointsToRefresh.Add((s + 1) % wpCount);
                    }
                }
            }

            for (int i = 0; i < segEntities.Count; i++)
            {
                Entity seg = segEntities[i];
                // Clear cached PathTargets so RoutePathSystem.SetupPathfind does not early-out on identical lanes
                if (EntityManager.HasComponent<PathTargets>(seg))
                    EntityManager.SetComponentData(seg, default(PathTargets));

                if (!EntityManager.HasComponent<Updated>(seg))
                    EntityManager.AddComponentData(seg, default(Updated));
            }

            var wpEntities = new List<Entity>();
            var stopEntities = new List<Entity>();
            var attachedEdges = new HashSet<Entity>();
            if (EntityManager.HasBuffer<RouteWaypoint>(routeEntity))
            {
                var wps = EntityManager.GetBuffer<RouteWaypoint>(routeEntity);
                for (int w = 0; w < wps.Length; w++)
                {
                    if (onlyBrokenSegments && !waypointsToRefresh.Contains(w))
                        continue;

                    Entity wp = wps[w].m_Waypoint;
                    if (wp == Entity.Null || !EntityManager.Exists(wp))
                        continue;

                    wpEntities.Add(wp);
                    if (EntityManager.HasComponent<Connected>(wp))
                    {
                        Entity stop = EntityManager.GetComponentData<Connected>(wp).m_Connected;
                        if (stop != Entity.Null && EntityManager.Exists(stop))
                        {
                            stopEntities.Add(stop);
                            if (EntityManager.HasComponent<Attached>(stop))
                            {
                                Entity parentEdge = EntityManager.GetComponentData<Attached>(stop).m_Parent;
                                if (parentEdge != Entity.Null && EntityManager.Exists(parentEdge))
                                    attachedEdges.Add(parentEdge);
                            }
                        }
                    }
                }
            }

            if (attachedEdges.Count > 0)
                MarkEdgesUpdatedWithNodes(attachedEdges);

            for (int i = 0; i < stopEntities.Count; i++)
            {
                Entity stop = stopEntities[i];
                if (!EntityManager.HasComponent<Updated>(stop))
                    EntityManager.AddComponentData(stop, default(Updated));
            }

            for (int i = 0; i < wpEntities.Count; i++)
            {
                Entity wp = wpEntities[i];
                if (!EntityManager.HasComponent<Updated>(wp))
                    EntityManager.AddComponentData(wp, default(Updated));
            }

            if (segEntities.Count > 0 || !onlyBrokenSegments)
            {
                if (!EntityManager.HasComponent<Updated>(routeEntity))
                    EntityManager.AddComponentData(routeEntity, default(Updated));
            }
        }

        private void ExecuteRepairBrokenTramLines()
        {
            int inspected = 0;
            int refreshed = 0;

            using var lines = _existingTramRouteQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < lines.Length; i++)
            {
                Entity lineEnt = lines[i];
                if (!IsTramRouteEntity(lineEnt))
                    continue;
                inspected++;

                bool hasBroken = false;
                if (EntityManager.HasBuffer<RouteSegment>(lineEnt))
                {
                    var segs = EntityManager.GetBuffer<RouteSegment>(lineEnt);
                    for (int s = 0; s < segs.Length; s++)
                    {
                        Entity seg = segs[s].m_Segment;
                        if (seg != Entity.Null && EntityManager.HasComponent<PathInformation>(seg))
                        {
                            var info = EntityManager.GetComponentData<PathInformation>(seg);
                            if (IsSegmentPathFailed(in info))
                            {
                                hasBroken = true;
                                break;
                            }
                        }
                    }
                }

                // Also ensure edges under stops are refreshed so WaypointConnectionSystem re-snaps after track edits
                if (hasBroken || EntityManager.HasBuffer<RouteWaypoint>(lineEnt))
                {
                    if (EntityManager.HasBuffer<RouteWaypoint>(lineEnt))
                    {
                        var edgesToRefresh = new HashSet<Entity>();
                        var wps = EntityManager.GetBuffer<RouteWaypoint>(lineEnt);
                        for (int w = 0; w < wps.Length; w++)
                        {
                            Entity wp = wps[w].m_Waypoint;
                            if (wp != Entity.Null && EntityManager.HasComponent<Connected>(wp))
                            {
                                Entity stop = EntityManager.GetComponentData<Connected>(wp).m_Connected;
                                if (stop != Entity.Null && EntityManager.HasComponent<Attached>(stop))
                                {
                                    Entity edge = EntityManager.GetComponentData<Attached>(stop).m_Parent;
                                    if (edge != Entity.Null && EntityManager.Exists(edge))
                                        edgesToRefresh.Add(edge);
                                }
                            }
                        }

                        if (edgesToRefresh.Count > 0)
                            MarkEdgesUpdatedWithNodes(edgesToRefresh);
                    }

                    RefreshRoutePathfinding(lineEnt, onlyBrokenSegments: hasBroken);
                    refreshed++;
                }
            }

            ProgressText = ModLocalization.Format("AutoTramLines.Status.RepairCompleted",
                "Repaired tram lines: {0} routes inspected, {1} lines refreshed.", inspected, refreshed);
            CustomizationStatus = ProgressText;
            PlanRevision++;
            log.Info($"RepairBrokenTramLines: {inspected} inspected, {refreshed} refreshed.");
        }

        private Entity ResolveStopEntityByIndex(int entityIndex)
        {
            using var stops = _existingTramStopQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < stops.Length; i++)
            {
                if (stops[i].Index == entityIndex)
                    return stops[i];
            }
            return Entity.Null;
        }
    }
}
