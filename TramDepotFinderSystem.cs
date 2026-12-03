using System;
using System.Collections.Generic;
using Colossal.Logging;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoTramLines
{
    public class TramHubInfo
    {
        public Entity HubEntity;
        public float3 Position;
        public bool IsDepot;
        public bool IsTramStation;
        public bool IsOtherTransitHub;
        public EnergyTypes SupportedEnergy;
        public int IslandId = -1;
        public List<Entity> SeedEdges = new List<Entity>();
        public List<int> SeedLaneStates = new List<int>();
        public List<Entity> PlatformStopEntities = new List<Entity>();
    }

    public partial class TramDepotFinderSystem : GameSystemBase
    {
        private static readonly ILog log = LogManager.GetLogger($"{nameof(AutoTramLines)}.{nameof(TramDepotFinderSystem)}");

        private EntityQuery _depotQuery;
        private EntityQuery _stationQuery;
        private EntityQuery _publicStationQuery;
        private EntityQuery _tramStopQuery;
        private TramNetworkScanner _scanner;

        public List<TramHubInfo> TramDepots { get; } = new List<TramHubInfo>();
        public List<TramHubInfo> TramStations { get; } = new List<TramHubInfo>();
        public List<TramHubInfo> AllTramHubs { get; } = new List<TramHubInfo>();
        public List<TramHubInfo> IntermodalHubs { get; } = new List<TramHubInfo>();
        public Dictionary<Entity, TramHubInfo> HubLookup { get; } = new Dictionary<Entity, TramHubInfo>();
        public Dictionary<Entity, List<Entity>> StationToPlatforms { get; } = new Dictionary<Entity, List<Entity>>();
        public List<Entity> ExistingTracksideStops { get; } = new List<Entity>();
        public List<Entity> ExistingStationStops { get; } = new List<Entity>();

        protected override void OnCreate()
        {
            base.OnCreate();

            _depotQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Game.Buildings.TransportDepot>(),
                    ComponentType.ReadOnly<Transform>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                    ComponentType.ReadOnly<Game.Net.OutsideConnection>()
                }
            });

            _stationQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Game.Buildings.TransportStation>(),
                    ComponentType.ReadOnly<Transform>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                    ComponentType.ReadOnly<Game.Net.OutsideConnection>()
                }
            });

            _publicStationQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<PublicTransportStation>(),
                    ComponentType.ReadOnly<Transform>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>(),
                    ComponentType.ReadOnly<Game.Net.OutsideConnection>()
                }
            });

            _tramStopQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Routes.TransportStop>(),
                    ComponentType.ReadOnly<Game.Routes.TramStop>(),
                    ComponentType.ReadOnly<PrefabRef>(),
                    ComponentType.ReadOnly<Transform>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>()
                }
            });
        }

        protected override void OnUpdate()
        {
            // Driven explicitly via ScanHubsNow() right after TramNetworkScanner.ScanNow().
        }

        public void ScanHubsNow()
        {
            _scanner ??= World.GetOrCreateSystemManaged<TramNetworkScanner>();

            TramDepots.Clear();
            TramStations.Clear();
            AllTramHubs.Clear();
            IntermodalHubs.Clear();
            HubLookup.Clear();
            StationToPlatforms.Clear();
            ExistingTracksideStops.Clear();
            ExistingStationStops.Clear();

            // 1. Index existing tram stops (separating trackside public stops from station platform bays)
            using (var stopEntities = _tramStopQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < stopEntities.Length; i++)
                {
                    Entity stopEnt = stopEntities[i];
                    Entity ownerBuilding = FindOwnerBuilding(stopEnt);

                    if (ownerBuilding != Entity.Null)
                    {
                        ExistingStationStops.Add(stopEnt);
                        if (!StationToPlatforms.TryGetValue(ownerBuilding, out var list))
                        {
                            list = new List<Entity>(4);
                            StationToPlatforms[ownerBuilding] = list;
                        }
                        list.Add(stopEnt);
                    }
                    else
                    {
                        ExistingTracksideStops.Add(stopEnt);
                    }
                }
            }

            // 2. Discover Tram Depots (TransportType.Tram)
            using (var depotEntities = _depotQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < depotEntities.Length; i++)
                {
                    Entity depotEnt = depotEntities[i];
                    var prefabRef = EntityManager.GetComponentData<PrefabRef>(depotEnt);
                    if (prefabRef.m_Prefab == Entity.Null || !EntityManager.HasComponent<TransportDepotData>(prefabRef.m_Prefab))
                        continue;

                    var depotData = EntityManager.GetComponentData<TransportDepotData>(prefabRef.m_Prefab);
                    if (EntityManager.HasBuffer<InstalledUpgrade>(depotEnt))
                    {
                        UpgradeUtils.CombineStats(EntityManager, ref depotData, EntityManager.GetBuffer<InstalledUpgrade>(depotEnt));
                    }

                    if (depotData.m_TransportType != TransportType.Tram)
                        continue;

                    var tform = EntityManager.GetComponentData<Transform>(depotEnt);
                    var hub = new TramHubInfo
                    {
                        HubEntity = depotEnt,
                        Position = tform.m_Position,
                        IsDepot = true,
                        IsTramStation = StationToPlatforms.ContainsKey(depotEnt),
                        SupportedEnergy = depotData.m_EnergyTypes
                    };

                    if (StationToPlatforms.TryGetValue(depotEnt, out var bays))
                        hub.PlatformStopEntities.AddRange(bays);

                    CollectBuildingSeedEdges(depotEnt, tform.m_Position, hub);
                    TramDepots.Add(hub);
                    AllTramHubs.Add(hub);
                    HubLookup[depotEnt] = hub;
                }
            }

            // 3. Discover Tram Stations & Intermodal Hubs
            var seenStations = new HashSet<Entity>();
            ScanStationQuery(_stationQuery, seenStations);
            ScanStationQuery(_publicStationQuery, seenStations);

            log.Info($"Hub scan: {TramDepots.Count} tram depot(s), {TramStations.Count} tram station(s), {IntermodalHubs.Count} intermodal hub(s), {ExistingTracksideStops.Count} trackside stops, {ExistingStationStops.Count} station bays.");
        }

        private void ScanStationQuery(EntityQuery query, HashSet<Entity> seen)
        {
            using var entities = query.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                Entity ent = entities[i];
                if (!seen.Add(ent))
                    continue;
                if (HubLookup.ContainsKey(ent))
                    continue;

                var tform = EntityManager.GetComponentData<Transform>(ent);
                bool hasTramBays = StationToPlatforms.TryGetValue(ent, out var bays) && bays.Count > 0;

                var hub = new TramHubInfo
                {
                    HubEntity = ent,
                    Position = tform.m_Position,
                    IsDepot = false,
                    IsTramStation = hasTramBays,
                    IsOtherTransitHub = !hasTramBays
                };

                if (hasTramBays)
                    hub.PlatformStopEntities.AddRange(bays);

                CollectBuildingSeedEdges(ent, tform.m_Position, hub);

                if (hasTramBays || (HasSubNetTramEdges(ent) && hub.SeedEdges.Count > 0))
                {
                    hub.IsTramStation = true;
                    hub.IsOtherTransitHub = false;
                    TramStations.Add(hub);
                    AllTramHubs.Add(hub);
                    HubLookup[ent] = hub;
                }
                else
                {
                    // Bus/Train/Metro/Ship/Air station useful when ConnectTransitHubs is toggled on
                    IntermodalHubs.Add(hub);
                }
            }
        }

        private bool HasSubNetTramEdges(Entity buildingEntity)
        {
            if (!EntityManager.HasBuffer<Game.Net.SubNet>(buildingEntity))
                return false;

            var subNets = EntityManager.GetBuffer<Game.Net.SubNet>(buildingEntity);
            for (int s = 0; s < subNets.Length; s++)
            {
                Entity sub = subNets[s].m_SubNet;
                if (_scanner.EdgeLookup.ContainsKey(sub))
                    return true;
            }
            return false;
        }

        private void CollectBuildingSeedEdges(Entity buildingEntity, float3 buildingPos, TramHubInfo hub)
        {
            var seenEdges = new HashSet<Entity>();

            void AddEdgeAndStates(Entity edgeEnt)
            {
                if (edgeEnt == Entity.Null || !seenEdges.Add(edgeEnt))
                    return;
                if (!_scanner.EdgeLookup.TryGetValue(edgeEnt, out var rec))
                    return;

                hub.SeedEdges.Add(edgeEnt);
                for (int l = 0; l < rec.TrackLanes.Count; l++)
                {
                    var tl = rec.TrackLanes[l];
                    if (tl.ForwardStateId >= 0)
                        hub.SeedLaneStates.Add(tl.ForwardStateId);
                    if (tl.ReverseTwowayStateId >= 0)
                        hub.SeedLaneStates.Add(tl.ReverseTwowayStateId);
                }
            }

            // 1. SubNet edges inside depot/station lot
            if (EntityManager.HasBuffer<Game.Net.SubNet>(buildingEntity))
            {
                var subNets = EntityManager.GetBuffer<Game.Net.SubNet>(buildingEntity);
                for (int i = 0; i < subNets.Length; i++)
                {
                    Entity sub = subNets[i].m_SubNet;
                    if (_scanner.EdgeLookup.ContainsKey(sub))
                    {
                        AddEdgeAndStates(sub);
                    }
                    else if (_scanner.NodeToEdges.TryGetValue(sub, out var nodeEdges))
                    {
                        for (int n = 0; n < nodeEdges.Count; n++)
                            AddEdgeAndStates(nodeEdges[n].EdgeEntity);
                    }
                }
            }

            // 2. Building roadside front edge
            if (EntityManager.HasComponent<Building>(buildingEntity))
            {
                Entity roadEdge = EntityManager.GetComponentData<Building>(buildingEntity).m_RoadEdge;
                AddEdgeAndStates(roadEdge);
            }

            // 3. Nearest tram edges near SpawnLocationElements or building Transform (within 55m)
            var anchorPoints = new List<float3>(4) { buildingPos };
            if (EntityManager.HasBuffer<SpawnLocationElement>(buildingEntity))
            {
                var spawns = EntityManager.GetBuffer<SpawnLocationElement>(buildingEntity);
                for (int s = 0; s < spawns.Length; s++)
                {
                    Entity loc = spawns[s].m_SpawnLocation;
                    if (loc != Entity.Null && EntityManager.Exists(loc) && EntityManager.HasComponent<Transform>(loc))
                        anchorPoints.Add(EntityManager.GetComponentData<Transform>(loc).m_Position);
                }
            }

            if (hub.SeedEdges.Count == 0)
            {
                float bestDistSq = 70f * 70f;
                Entity bestEdge = Entity.Null;

                for (int e = 0; e < _scanner.TramEdges.Count; e++)
                {
                    var rec = _scanner.TramEdges[e];
                    for (int p = 0; p < anchorPoints.Count; p++)
                    {
                        float dSq = math.distancesq(rec.MidPos.xz, anchorPoints[p].xz);
                        float dStartSq = math.distancesq(rec.StartPos.xz, anchorPoints[p].xz);
                        float dEndSq = math.distancesq(rec.EndPos.xz, anchorPoints[p].xz);
                        float minEdgeDistSq = math.min(dSq, math.min(dStartSq, dEndSq));
                        if (minEdgeDistSq < bestDistSq)
                        {
                            bestDistSq = minEdgeDistSq;
                            bestEdge = rec.EdgeEntity;
                        }
                    }
                }

                if (bestEdge != Entity.Null)
                    AddEdgeAndStates(bestEdge);
            }
        }

        private Entity FindOwnerBuilding(Entity entity)
        {
            Entity cur = entity;
            int safety = 0;
            while (safety++ < 8 && EntityManager.HasComponent<Owner>(cur))
            {
                Entity owner = EntityManager.GetComponentData<Owner>(cur).m_Owner;
                if (owner == Entity.Null || !EntityManager.Exists(owner))
                    break;
                if (EntityManager.HasComponent<Building>(owner) &&
                    !EntityManager.HasComponent<Game.Objects.OutsideConnection>(owner))
                {
                    return owner;
                }
                cur = owner;
            }
            return Entity.Null;
        }
    }
}
