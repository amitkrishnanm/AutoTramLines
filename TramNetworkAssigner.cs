using System;
using System.Collections.Generic;
using Colossal.Logging;
using Game;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoTramLines
{
    public class TrackIslandInfo
    {
        public int IslandId;
        public List<TramEdgeRecord> Edges = new List<TramEdgeRecord>();
        public List<TramHubInfo> Depots = new List<TramHubInfo>();
        public List<TramHubInfo> Stations = new List<TramHubInfo>();
        public float TotalLengthMeters;
        public bool HasDepot => Depots.Count > 0;
    }

    public partial class TramNetworkAssigner : GameSystemBase
    {
        private static readonly ILog log = LogManager.GetLogger($"{nameof(AutoTramLines)}.{nameof(TramNetworkAssigner)}");

        private TramNetworkScanner _scanner;
        private TramDepotFinderSystem _depotFinder;

        public List<TrackIslandInfo> Islands { get; } = new List<TrackIslandInfo>();
        public bool[] StateForwardReachable { get; private set; } = Array.Empty<bool>();
        public bool[] StateBackwardReachable { get; private set; } = Array.Empty<bool>();
        public bool[] StateValidRoundTrip { get; private set; } = Array.Empty<bool>();
        public bool[] EdgeHasValidRoundTrip { get; private set; } = Array.Empty<bool>();
        public Dictionary<Entity, Entity> EdgeToNearestHub { get; } = new Dictionary<Entity, Entity>();
        public Dictionary<Entity, float> EdgeDistanceToHub { get; } = new Dictionary<Entity, float>();
        public HashSet<int> DeadEndStubEdgeIndices { get; } = new HashSet<int>();
        public Dictionary<int, float> DeadEndStubLengthByEdge { get; } = new Dictionary<int, float>();
        public NetworkHealthSummary HealthSummary { get; private set; } = new NetworkHealthSummary();

        protected override void OnUpdate()
        {
            // Driven explicitly during plan / diagnostics evaluation.
        }

        public NetworkHealthSummary AnalyzeNow()
        {
            _scanner ??= World.GetOrCreateSystemManaged<TramNetworkScanner>();
            _depotFinder ??= World.GetOrCreateSystemManaged<TramDepotFinderSystem>();

            _scanner.ScanNow();
            _depotFinder.ScanHubsNow();

            Islands.Clear();
            EdgeToNearestHub.Clear();
            EdgeDistanceToHub.Clear();
            DeadEndStubEdgeIndices.Clear();
            DeadEndStubLengthByEdge.Clear();

            int edgeCount = _scanner.TramEdges.Count;
            int stateCount = _scanner.LaneStates.Count;

            StateForwardReachable = new bool[stateCount];
            StateBackwardReachable = new bool[stateCount];
            StateValidRoundTrip = new bool[stateCount];
            EdgeHasValidRoundTrip = new bool[edgeCount];

            // 1. Compute undirected Track Islands (edges connected by shared nodes or lane transitions)
            ComputeTrackIslands();

            // 2. Match hubs (depots + stations) to their IslandId
            foreach (var hub in _depotFinder.AllTramHubs)
            {
                hub.IslandId = -1;
                for (int s = 0; s < hub.SeedEdges.Count; s++)
                {
                    if (_scanner.EdgeLookup.TryGetValue(hub.SeedEdges[s], out var rec) && rec.IslandId >= 0)
                    {
                        hub.IslandId = rec.IslandId;
                        break;
                    }
                }

                if (hub.IslandId >= 0 && hub.IslandId < Islands.Count)
                {
                    if (hub.IsDepot)
                        Islands[hub.IslandId].Depots.Add(hub);
                    else if (hub.IsTramStation)
                        Islands[hub.IslandId].Stations.Add(hub);
                }
            }

            // 3. Forward & Backward BFS from all Tram Depot seed lane states
            var fwdQueue = new Queue<int>();
            var bwdQueue = new Queue<int>();

            for (int d = 0; d < _depotFinder.TramDepots.Count; d++)
            {
                var depot = _depotFinder.TramDepots[d];
                for (int s = 0; s < depot.SeedLaneStates.Count; s++)
                {
                    int stateId = depot.SeedLaneStates[s];
                    if (stateId >= 0 && stateId < stateCount)
                    {
                        if (!StateForwardReachable[stateId])
                        {
                            StateForwardReachable[stateId] = true;
                            fwdQueue.Enqueue(stateId);
                        }
                        if (!StateBackwardReachable[stateId])
                        {
                            StateBackwardReachable[stateId] = true;
                            bwdQueue.Enqueue(stateId);
                        }
                    }
                }
            }

            while (fwdQueue.Count > 0)
            {
                int cur = fwdQueue.Dequeue();
                var outgoing = _scanner.LaneStates[cur].Outgoing;
                for (int i = 0; i < outgoing.Count; i++)
                {
                    int nxt = outgoing[i].TargetStateId;
                    if (!StateForwardReachable[nxt])
                    {
                        StateForwardReachable[nxt] = true;
                        fwdQueue.Enqueue(nxt);
                    }
                }
            }

            while (bwdQueue.Count > 0)
            {
                int cur = bwdQueue.Dequeue();
                var incoming = _scanner.LaneStates[cur].IncomingStateIds;
                for (int i = 0; i < incoming.Count; i++)
                {
                    int prev = incoming[i];
                    if (!StateBackwardReachable[prev])
                    {
                        StateBackwardReachable[prev] = true;
                        bwdQueue.Enqueue(prev);
                    }
                }
            }

            for (int s = 0; s < stateCount; s++)
            {
                if (StateForwardReachable[s] && StateBackwardReachable[s])
                {
                    StateValidRoundTrip[s] = true;
                    EdgeHasValidRoundTrip[_scanner.LaneStates[s].EdgeIndex] = true;
                }
            }

            // 4. Nearest Hub distance assignment over valid round-trip edges
            AssignNearestHubs(stateCount);

            // 5. Build Track Health Summary (Disconnected Islands, Dead-End Stubs, Valid Turnarounds)
            var summary = BuildDiagnostics();
            HealthSummary = summary;
            return summary;
        }

        private void ComputeTrackIslands()
        {
            int edgeCount = _scanner.TramEdges.Count;
            bool[] visited = new bool[edgeCount];
            var queue = new Queue<int>();

            for (int startIdx = 0; startIdx < edgeCount; startIdx++)
            {
                if (visited[startIdx])
                    continue;

                int islandId = Islands.Count;
                var island = new TrackIslandInfo { IslandId = islandId };
                Islands.Add(island);

                visited[startIdx] = true;
                queue.Enqueue(startIdx);

                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    var rec = _scanner.TramEdges[idx];
                    rec.IslandId = islandId;
                    island.Edges.Add(rec);
                    if (!rec.IsBuildingOwned)
                        island.TotalLengthMeters += rec.Length;

                    VisitIncidentNode(rec.StartNode, visited, queue);
                    VisitIncidentNode(rec.EndNode, visited, queue);

                    // Also connect via lane transitions (in case sub-net anchors connect edges without shared top-level node)
                    for (int l = 0; l < rec.TrackLanes.Count; l++)
                    {
                        var tl = rec.TrackLanes[l];
                        VisitStateNeighbors(tl.ForwardStateId, visited, queue);
                        VisitStateNeighbors(tl.ReverseTwowayStateId, visited, queue);
                    }
                }
            }
        }

        private void VisitIncidentNode(Entity nodeEnt, bool[] visited, Queue<int> queue)
        {
            if (nodeEnt == Entity.Null || !_scanner.NodeToEdges.TryGetValue(nodeEnt, out var list))
                return;

            for (int i = 0; i < list.Count; i++)
            {
                int nIdx = list[i].EdgeIndex;
                if (!visited[nIdx])
                {
                    visited[nIdx] = true;
                    queue.Enqueue(nIdx);
                }
            }
        }

        private void VisitStateNeighbors(int stateId, bool[] visited, Queue<int> queue)
        {
            if (stateId < 0)
                return;

            var st = _scanner.LaneStates[stateId];
            for (int i = 0; i < st.Outgoing.Count; i++)
            {
                int eIdx = _scanner.LaneStates[st.Outgoing[i].TargetStateId].EdgeIndex;
                if (!visited[eIdx])
                {
                    visited[eIdx] = true;
                    queue.Enqueue(eIdx);
                }
            }
            for (int i = 0; i < st.IncomingStateIds.Count; i++)
            {
                int eIdx = _scanner.LaneStates[st.IncomingStateIds[i]].EdgeIndex;
                if (!visited[eIdx])
                {
                    visited[eIdx] = true;
                    queue.Enqueue(eIdx);
                }
            }
        }

        private void AssignNearestHubs(int stateCount)
        {
            var hubs = new List<TramHubInfo>(_depotFinder.TramStations.Count + _depotFinder.TramDepots.Count);
            hubs.AddRange(_depotFinder.TramStations);
            hubs.AddRange(_depotFinder.TramDepots);

            if (hubs.Count == 0 || stateCount == 0)
                return;

            // Multi-source BFS/Dijkstra weighting (station priority is natural since we want hub-anchored lines first)
            float[] bestStateCost = new float[stateCount];
            Entity[] bestStateHub = new Entity[stateCount];
            for (int i = 0; i < stateCount; i++)
                bestStateCost[i] = float.MaxValue;

            var open = new Queue<int>();
            for (int h = 0; h < hubs.Count; h++)
            {
                var hub = hubs[h];
                for (int s = 0; s < hub.SeedLaneStates.Count; s++)
                {
                    int stId = hub.SeedLaneStates[s];
                    if (stId < 0 || stId >= stateCount || !StateValidRoundTrip[stId])
                        continue;

                    float initialCost = hub.IsTramStation ? 0f : 50f;
                    if (initialCost < bestStateCost[stId])
                    {
                        bestStateCost[stId] = initialCost;
                        bestStateHub[stId] = hub.HubEntity;
                        open.Enqueue(stId);
                    }
                }
            }

            while (open.Count > 0)
            {
                int cur = open.Dequeue();
                var curState = _scanner.LaneStates[cur];
                float curCost = bestStateCost[cur] + curState.Length;
                Entity curHub = bestStateHub[cur];

                for (int i = 0; i < curState.Outgoing.Count; i++)
                {
                    var trans = curState.Outgoing[i];
                    int nxt = trans.TargetStateId;
                    if (!StateValidRoundTrip[nxt])
                        continue;

                    float nxtCost = curCost + trans.TransitionCost;
                    if (nxtCost < bestStateCost[nxt])
                    {
                        bestStateCost[nxt] = nxtCost;
                        bestStateHub[nxt] = curHub;
                        open.Enqueue(nxt);
                    }
                }
            }

            for (int s = 0; s < stateCount; s++)
            {
                if (bestStateHub[s] == Entity.Null)
                    continue;
                Entity edgeEnt = _scanner.LaneStates[s].EdgeEntity;
                if (!EdgeDistanceToHub.TryGetValue(edgeEnt, out float prevDist) || bestStateCost[s] < prevDist)
                {
                    EdgeDistanceToHub[edgeEnt] = bestStateCost[s];
                    EdgeToNearestHub[edgeEnt] = bestStateHub[s];
                }
            }
        }

        private NetworkHealthSummary BuildDiagnostics()
        {
            var summary = new NetworkHealthSummary
            {
                TrackEdgeCount = _scanner.TramEdges.Count,
                IslandCount = Islands.Count,
                TramDepotCount = _depotFinder.TramDepots.Count,
                TramStationCount = _depotFinder.TramStations.Count,
                ExistingStopCount = _depotFinder.ExistingTracksideStops.Count + _depotFinder.ExistingStationStops.Count
            };

            int publicEdgeCount = 0;
            for (int e = 0; e < _scanner.TramEdges.Count; e++)
            {
                if (!_scanner.TramEdges[e].IsBuildingOwned)
                    publicEdgeCount++;
            }

            int disconnectedIslandDisplayNum = 0;
            for (int i = 0; i < Islands.Count; i++)
            {
                var island = Islands[i];
                bool hasPublicEdge = false;
                TramEdgeRecord repEdge = null;
                foreach (var edge in island.Edges)
                {
                    if (!edge.IsBuildingOwned)
                    {
                        hasPublicEdge = true;
                        repEdge ??= edge;
                    }
                }

                if (!hasPublicEdge)
                    continue;

                if (island.HasDepot)
                {
                    summary.ReachableIslandCount++;
                }
                else
                {
                    summary.DisconnectedIslandCount++;
                    disconnectedIslandDisplayNum++;
                    float km = math.max(0.01f, island.TotalLengthMeters / 1000f);
                    summary.Diagnostics.Add(new NetworkDiagnosticItem
                    {
                        Kind = "DisconnectedIsland",
                        EdgeEntityIndex = repEdge.EdgeEntity.Index,
                        X = repEdge.MidPos.x,
                        Y = repEdge.MidPos.y,
                        Z = repEdge.MidPos.z,
                        LengthMeters = island.TotalLengthMeters,
                        Title = ModLocalization.Format("AutoTramLines.Status.DiagIslandTitle", "Disconnected Track Area #{0}", disconnectedIslandDisplayNum),
                        Detail = ModLocalization.Format("AutoTramLines.Status.DiagIslandDetail", "{0} track segments ({1} km) have no reachable Tram Depot.", island.Edges.Count, km.ToString("0.00"))
                    });
                }
            }

            // Detect double-track dead-end stubs on depot-reachable islands
            var stubVisited = new HashSet<int>();
            for (int i = 0; i < _scanner.TramEdges.Count; i++)
            {
                var rec = _scanner.TramEdges[i];
                if (rec.IsBuildingOwned || rec.IslandId < 0 || !Islands[rec.IslandId].HasDepot)
                    continue;

                if (EdgeHasValidRoundTrip[i])
                {
                    // Count Twoway termini on valid depot-connected edges
                    if (rec.HasTwowayLane && (IsPhysicalDeadEnd(rec.StartNode) || IsPhysicalDeadEnd(rec.EndNode)))
                        summary.TwowayTerminusCount++;

                    continue;
                }

                DeadEndStubEdgeIndices.Add(i);

                if (stubVisited.Contains(i))
                    continue;

                // BFS contiguous dead-end stub branch to report 1 diagnostic marker at the outermost tip
                var branchEdges = new List<TramEdgeRecord>();
                var q = new Queue<TramEdgeRecord>();
                stubVisited.Add(i);
                q.Enqueue(rec);

                float branchLength = 0f;
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    branchEdges.Add(cur);
                    branchLength += cur.Length;

                    CollectStubNeighbors(cur.StartNode, stubVisited, q);
                    CollectStubNeighbors(cur.EndNode, stubVisited, q);
                }

                for (int b = 0; b < branchEdges.Count; b++)
                    DeadEndStubLengthByEdge[branchEdges[b].EdgeIndex] = branchLength;

                if (branchLength < 12f)
                    continue;

                // Pick outer tip node position (node with only 1 connected edge, else furthest from any valid edge)
                TramEdgeRecord tipEdge = branchEdges[0];
                float3 tipPos = tipEdge.MidPos;
                for (int b = 0; b < branchEdges.Count; b++)
                {
                    var be = branchEdges[b];
                    if (IsPhysicalDeadEnd(be.EndNode))
                    {
                        tipEdge = be;
                        tipPos = be.EndPos;
                        break;
                    }
                    if (IsPhysicalDeadEnd(be.StartNode))
                    {
                        tipEdge = be;
                        tipPos = be.StartPos;
                        break;
                    }
                }

                summary.DeadEndStubCount++;
                summary.Diagnostics.Add(new NetworkDiagnosticItem
                {
                    Kind = "DeadEndStub",
                    EdgeEntityIndex = tipEdge.EdgeEntity.Index,
                    X = tipPos.x,
                    Y = tipPos.y,
                    Z = tipPos.z,
                    LengthMeters = branchLength,
                    Title = ModLocalization.Translate("AutoTramLines.Status.DiagStubTitle", "Dead-End Double-Track Stub"),
                    Detail = ModLocalization.Format("AutoTramLines.Status.DiagStubDetail", "{0}m double-track stub cannot reverse without a turning loop or single-track terminus.", (int)math.round(branchLength))
                });
            }

            // Estimate turning loops: junction nodes on valid network where an edge loops back / 1-edge degree 1+turnaround
            for (int e = 0; e < _scanner.TramEdges.Count; e++)
            {
                if (!EdgeHasValidRoundTrip[e] || _scanner.TramEdges[e].IsBuildingOwned)
                    continue;
                if (_scanner.TramEdges[e].HasTwowayLane)
                    continue;

                // If a valid double/oneway track edge has a 1-track loop or self-connecting turnaround node
                if (!_scanner.TramEdges[e].HasForwardLane || !_scanner.TramEdges[e].HasBackwardLane)
                    summary.TurningLoopCount++;
            }
            summary.TurningLoopCount = math.max(0, summary.TurningLoopCount / 2);

            summary.CanPlan = publicEdgeCount > 0 && summary.TramDepotCount > 0 && summary.ReachableIslandCount > 0;
            if (publicEdgeCount == 0)
            {
                summary.PrimaryWarning = ModLocalization.Translate("AutoTramLines.Status.NoTracks",
                    "No existing tram tracks found in city. Lay tram tracks or upgrade streets with tram tracks first.");
            }
            else if (summary.TramDepotCount == 0)
            {
                summary.PrimaryWarning = ModLocalization.Translate("AutoTramLines.Status.NoDepot",
                    "No Tram Depot found! Please build at least one Tram Depot connected to your tram tracks first.");
            }
            else if (summary.ReachableIslandCount == 0)
            {
                summary.PrimaryWarning = ModLocalization.Format("AutoTramLines.Status.NoDepotConnection",
                    "Built tram tracks exist ({0} separate area(s)), but none are connected to a Tram Depot.", summary.IslandCount);
            }

            log.Info($"Track health: {summary.IslandCount} island(s) ({summary.ReachableIslandCount} with depot), {summary.DeadEndStubCount} dead-end stub(s), {summary.TwowayTerminusCount} two-way termini.");
            return summary;
        }

        private void CollectStubNeighbors(Entity nodeEnt, HashSet<int> visited, Queue<TramEdgeRecord> queue)
        {
            if (nodeEnt == Entity.Null || !_scanner.NodeToEdges.TryGetValue(nodeEnt, out var list))
                return;

            for (int i = 0; i < list.Count; i++)
            {
                var nRec = list[i];
                if (nRec.IsBuildingOwned || EdgeHasValidRoundTrip[nRec.EdgeIndex])
                    continue;
                if (visited.Add(nRec.EdgeIndex))
                    queue.Enqueue(nRec);
            }
        }

        private bool IsPhysicalDeadEnd(Entity nodeEnt)
        {
            return nodeEnt != Entity.Null &&
                   _scanner.NodeToEdges.TryGetValue(nodeEnt, out var list) &&
                   list.Count <= 1;
        }
    }
}
