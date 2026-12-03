using System;
using System.Collections.Generic;
using Colossal.Logging;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Color = UnityEngine.Color;

namespace AutoTramLines
{
    public partial class TramLineGenerator : GameSystemBase
    {
        private static readonly ILog log = LogManager.GetLogger($"{nameof(AutoTramLines)}.{nameof(TramLineGenerator)}");

        private enum GenerationStage
        {
            Idle,
            InstantiatingStops,
            WaitingForStopIndexing,
            InstantiatingRoutes,
            SettlingRoutes
        }

        public List<PlannedRoute> PlannedRoutes { get; } = new List<PlannedRoute>();
        public NetworkHealthSummary LatestDiagnostics { get; private set; } = new NetworkHealthSummary();
        public int PlanRevision { get; private set; }
        public int PlanVariantCounter { get; private set; }
        public string PlanStatus { get; private set; } = "idle"; // idle, planning, ready, building, done
        public string ProgressText { get; private set; } = "";
        public string StopsOnlyStatus { get; private set; } = "";
        public string CustomizationStatus { get; private set; } = "";
        public float ProgressPercent { get; private set; }
        public bool HasPlan => PlannedRoutes.Count > 0;
        public Entity ScopedDistrictEntity { get; private set; } = Entity.Null;

        private TramNetworkScanner _scanner;
        private TramDepotFinderSystem _depotFinder;
        private TramNetworkAssigner _assigner;
        private PrefabSystem _prefabSystem;
        private NameSystem _nameSystem;

        private EntityQuery _tramLinePrefabQuery;
        private EntityQuery _tramStopPrefabQuery;
        private EntityQuery _tramVehiclePrefabQuery;
        private EntityQuery _existingTramRouteQuery;
        private EntityQuery _existingTramStopQuery;
        private EntityQuery _districtQuery;

        private GenerationStage _stage = GenerationStage.Idle;
        private int _stageWaitFrames = 0;
        private int _pendingStopCursor = 0;
        private int _pendingRouteCursor = 0;
        private int _verifyPass = 0;
        private bool _assetsDiscoveredOnce = false;
        private int _warmupFrames = 0;
        private bool _autoPlanTriggeredOnLoad = false;

        // Deferred action requests queued from UIUpdate and executed safely in Modification1
        private bool _reqRefreshDiagnostics;
        private bool _reqCalculatePlan;
        private bool _reqIncrementVariant;
        private Entity _reqDistrict = Entity.Null;
        private bool _reqBuildPlan;
        private bool _reqDiscardPlan;
        private bool _reqPlaceStops;
        private Entity _reqPlaceStopsDistrict = Entity.Null;
        private bool _reqClearUnused;
        private Entity _reqClearUnusedDistrict = Entity.Null;
        private bool _reqDeleteAll;
        private bool _reqRepairLines;
        private bool _reqApplyTramType;
        private Entity _reqApplyTramDistrict = Entity.Null;
        private bool _reqApplyTicketPrice;
        private Entity _reqApplyPriceDistrict = Entity.Null;

        // Track entities created for the current build batch
        private readonly Dictionary<string, Entity> _builtStopEntitiesById = new Dictionary<string, Entity>();
        private readonly List<Entity> _createdRouteEntities = new List<Entity>();
        private readonly Dictionary<Entity, List<Entity>> _deferredRouteVehicles = new Dictionary<Entity, List<Entity>>();
        private readonly Dictionary<Entity, int> _deferredRoutePrices = new Dictionary<Entity, int>();

        private static readonly Color[] VibrantRainbowPalette =
        {
            new Color(0.92f, 0.26f, 0.21f, 1f), // Crimson
            new Color(0.13f, 0.59f, 0.95f, 1f), // Cobalt Blue
            new Color(0.18f, 0.75f, 0.45f, 1f), // Emerald Green
            new Color(0.98f, 0.55f, 0.12f, 1f), // Vivid Amber
            new Color(0.61f, 0.35f, 0.86f, 1f), // Violet
            new Color(0.06f, 0.73f, 0.78f, 1f), // Cyan
            new Color(0.93f, 0.28f, 0.60f, 1f), // Magenta
            new Color(0.55f, 0.78f, 0.16f, 1f), // Lime
            new Color(0.32f, 0.43f, 0.96f, 1f), // Indigo
            new Color(0.95f, 0.44f, 0.24f, 1f), // Tangerine
            new Color(0.10f, 0.64f, 0.60f, 1f), // Teal
            new Color(0.84f, 0.24f, 0.72f, 1f), // Orchid
        };

        private static readonly Color[] StationFamilyBases =
        {
            new Color(0.15f, 0.56f, 0.92f, 1f), // Steel Blue
            new Color(0.90f, 0.32f, 0.26f, 1f), // Tram Red
            new Color(0.16f, 0.72f, 0.44f, 1f), // Park Green
            new Color(0.95f, 0.58f, 0.12f, 1f), // Gold Amber
            new Color(0.58f, 0.34f, 0.85f, 1f), // Royal Purple
            new Color(0.07f, 0.72f, 0.77f, 1f), // Aqua
        };

        protected override void OnCreate()
        {
            base.OnCreate();

            _scanner = World.GetOrCreateSystemManaged<TramNetworkScanner>();
            _depotFinder = World.GetOrCreateSystemManaged<TramDepotFinderSystem>();
            _assigner = World.GetOrCreateSystemManaged<TramNetworkAssigner>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            _nameSystem = World.GetOrCreateSystemManaged<NameSystem>();

            _tramLinePrefabQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<RouteData>(),
                    ComponentType.ReadOnly<TransportLineData>()
                }
            });

            _tramStopPrefabQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<ObjectData>(),
                    ComponentType.ReadOnly<TransportStopData>(),
                    ComponentType.ReadOnly<RouteConnectionData>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Prefabs.OutsideConnectionData>(),
                    ComponentType.ReadOnly<PlaceholderObjectData>()
                }
            });

            _tramVehiclePrefabQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<PrefabData>(),
                    ComponentType.ReadOnly<VehicleData>(),
                    ComponentType.ReadOnly<ObjectData>(),
                    ComponentType.ReadOnly<TrainData>(),
                    ComponentType.ReadOnly<PublicTransportVehicleData>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Locked>(),
                    ComponentType.ReadOnly<PlaceholderObjectData>()
                }
            });

            _existingTramRouteQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Route>(),
                    ComponentType.ReadOnly<TransportLine>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            _existingTramStopQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Routes.TransportStop>(),
                    ComponentType.ReadOnly<Game.Routes.TramStop>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Objects.OutsideConnection>()
                }
            });

            _districtQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<District>(),
                    ComponentType.ReadOnly<Game.Areas.Node>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            ClearDeferredEndFrameActions();
            StopsOnlyStatus = "";
            CustomizationStatus = "";
            _autoPlanTriggeredOnLoad = false;
        }

        protected override void OnDestroy()
        {
            ClearDeferredEndFrameActions();
            base.OnDestroy();
        }

        protected override void OnUpdate()
        {
            if (!_assetsDiscoveredOnce)
            {
                if (++_warmupFrames >= 30)
                {
                    _assetsDiscoveredOnce = true;
                    UpdateDiscoveredPrefabs();
                    RefreshDiagnosticsInternal();
                }
            }

            if (!_autoPlanTriggeredOnLoad &&
                _assetsDiscoveredOnce &&
                Mod.setting != null &&
                Mod.setting.AutoGenerateOnLoad &&
                _stage == GenerationStage.Idle &&
                !HasPlan)
            {
                _autoPlanTriggeredOnLoad = true;
                RequestCalculatePlan(Entity.Null, incrementVariant: false);
            }

            // Apply any deferred vehicle models / fares once Game.Routes.InitializeSystem clears Created
            ProcessDeferredLineCustomization();

            if (_stage != GenerationStage.Idle)
            {
                AdvanceBuildPipeline();
                return;
            }

            if (_reqDiscardPlan)
            {
                _reqDiscardPlan = false;
                DiscardPlanInternal();
                return;
            }

            if (_reqDeleteAll)
            {
                _reqDeleteAll = false;
                ExecuteDeleteAllLinesAndStops();
                RefreshDiagnosticsInternal();
                return;
            }

            if (_reqClearUnused)
            {
                _reqClearUnused = false;
                Entity dist = _reqClearUnusedDistrict;
                _reqClearUnusedDistrict = Entity.Null;
                ExecuteClearUnusedStops(dist);
                RefreshDiagnosticsInternal();
                return;
            }

            if (_reqPlaceStops)
            {
                _reqPlaceStops = false;
                Entity dist = _reqPlaceStopsDistrict;
                _reqPlaceStopsDistrict = Entity.Null;
                ExecutePlaceStandaloneStops(dist);
                RefreshDiagnosticsInternal();
                return;
            }

            if (_reqRepairLines)
            {
                _reqRepairLines = false;
                ExecuteRepairBrokenTramLines();
                RefreshDiagnosticsInternal();
                return;
            }

            if (_reqApplyTramType)
            {
                _reqApplyTramType = false;
                Entity dist = _reqApplyTramDistrict;
                _reqApplyTramDistrict = Entity.Null;
                ExecuteApplyTramTypeToExistingLines(dist);
                return;
            }

            if (_reqApplyTicketPrice)
            {
                _reqApplyTicketPrice = false;
                Entity dist = _reqApplyPriceDistrict;
                _reqApplyPriceDistrict = Entity.Null;
                ExecuteApplyTicketPriceToExistingLines(dist);
                return;
            }

            if (_reqRefreshDiagnostics)
            {
                _reqRefreshDiagnostics = false;
                RefreshDiagnosticsInternal();
            }

            if (_reqCalculatePlan)
            {
                _reqCalculatePlan = false;
                Entity dist = _reqDistrict;
                bool incVar = _reqIncrementVariant;
                _reqDistrict = Entity.Null;
                _reqIncrementVariant = false;
                ExecuteCalculatePlan(dist, incVar);
                return;
            }

            if (_reqBuildPlan)
            {
                _reqBuildPlan = false;
                StartBuildPlan();
            }
        }

        // --- Public UI Request Entrypoints ---

        public void RequestRefreshDiagnostics() => _reqRefreshDiagnostics = true;

        public void RequestCalculatePlan(Entity districtEntity, bool incrementVariant)
        {
            if (_stage != GenerationStage.Idle)
                return;

            _reqDistrict = districtEntity;
            _reqIncrementVariant = incrementVariant;
            _reqCalculatePlan = true;
            PlanStatus = "planning";
            ProgressText = ModLocalization.Translate("AutoTramLines.Status.PlanningCorridors", "Scanning tram lanes and calculating valid routes...");
            ProgressPercent = 0.05f;
        }

        public void RequestBuildPlan()
        {
            if (_stage != GenerationStage.Idle || PlannedRoutes.Count == 0)
                return;
            _reqBuildPlan = true;
        }

        public void RequestDiscardPlan() => _reqDiscardPlan = true;

        public void RequestPlaceStandaloneStops(Entity districtEntity)
        {
            if (_stage != GenerationStage.Idle)
                return;
            _reqPlaceStopsDistrict = districtEntity;
            _reqPlaceStops = true;
        }

        public void RequestClearUnusedStops(Entity districtEntity)
        {
            if (_stage != GenerationStage.Idle)
                return;
            _reqClearUnusedDistrict = districtEntity;
            _reqClearUnused = true;
        }

        public void RequestDeleteAllLinesAndStops()
        {
            if (_stage != GenerationStage.Idle)
                return;
            _reqDeleteAll = true;
        }

        public void RequestRepairBrokenLines()
        {
            if (_stage != GenerationStage.Idle)
                return;
            _reqRepairLines = true;
        }

        public void RequestApplyTramType(Entity districtEntity)
        {
            _reqApplyTramDistrict = districtEntity;
            _reqApplyTramType = true;
        }

        public void RequestApplyTicketPrice(Entity districtEntity)
        {
            _reqApplyPriceDistrict = districtEntity;
            _reqApplyTicketPrice = true;
        }

        public void ToggleRoute(int routeId, bool enabled)
        {
            for (int i = 0; i < PlannedRoutes.Count; i++)
            {
                if (PlannedRoutes[i].RouteId == routeId)
                {
                    PlannedRoutes[i].Enabled = enabled;
                    PlanRevision++;
                    return;
                }
            }
        }

        public void ToggleStop(int routeId, string stopId, bool enabled)
        {
            for (int i = 0; i < PlannedRoutes.Count; i++)
            {
                if (PlannedRoutes[i].RouteId != routeId)
                    continue;

                var stops = PlannedRoutes[i].Stops;
                for (int s = 0; s < stops.Count; s++)
                {
                    if (stops[s].StopId == stopId)
                    {
                        stops[s].Enabled = enabled;
                        PlanRevision++;
                        return;
                    }
                }
            }
        }

        public void UpdatePlanColors(Setting.LineColorMode mode)
        {
            if (PlannedRoutes.Count == 0)
                return;

            var hubSubCounts = new Dictionary<int, int>();
            var hubIndexOrder = new Dictionary<int, int>();
            int nextHubIdx = 0;

            for (int i = 0; i < PlannedRoutes.Count; i++)
            {
                var route = PlannedRoutes[i];
                Color c;
                if (mode == Setting.LineColorMode.PerStation)
                {
                    if (!hubIndexOrder.TryGetValue(route.HubEntityIndex, out int hOrd))
                    {
                        hOrd = nextHubIdx++;
                        hubIndexOrder[route.HubEntityIndex] = hOrd;
                        hubSubCounts[route.HubEntityIndex] = 0;
                    }

                    int subIdx = hubSubCounts[route.HubEntityIndex];
                    hubSubCounts[route.HubEntityIndex] = subIdx + 1;

                    Color baseCol = StationFamilyBases[hOrd % StationFamilyBases.Length];
                    Color.RGBToHSV(baseCol, out float h, out float s, out float v);
                    float hueShift = ((subIdx % 5) - 2) * 0.03f;
                    float valShift = (subIdx % 2 == 0) ? 0f : -0.10f;
                    c = Color.HSVToRGB((h + hueShift + 1f) % 1f, math.clamp(s, 0.65f, 0.92f), math.clamp(v + valShift, 0.68f, 0.96f));
                }
                else
                {
                    c = VibrantRainbowPalette[i % VibrantRainbowPalette.Length];
                }

                ApplyColorToRoute(route, c);
            }

            PlanRevision++;
        }

        private void ApplyColorToRoute(PlannedRoute route, Color c)
        {
            byte r = (byte)math.clamp((int)math.round(c.r * 255f), 0, 255);
            byte g = (byte)math.clamp((int)math.round(c.g * 255f), 0, 255);
            byte b = (byte)math.clamp((int)math.round(c.b * 255f), 0, 255);
            route.ColorR = r;
            route.ColorG = g;
            route.ColorB = b;
            route.ColorHex = $"#{r:X2}{g:X2}{b:X2}";
        }

        private void DiscardPlanInternal()
        {
            PlannedRoutes.Clear();
            PlanStatus = "idle";
            ProgressText = ModLocalization.Translate("AutoTramLines.Status.PlanDiscardedNone", "Tram plan discarded. No stops or lines were placed.");
            ProgressPercent = 0f;
            PlanRevision++;
        }

        private void RefreshDiagnosticsInternal()
        {
            LatestDiagnostics = _assigner.AnalyzeNow();
            LatestDiagnostics.ExistingLineCount = CountExistingTramLines();
            PlanRevision++;
        }

        private int CountExistingTramLines()
        {
            int count = 0;
            using var routes = _existingTramRouteQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < routes.Length; i++)
            {
                if (IsTramRouteEntity(routes[i]))
                    count++;
            }
            return count;
        }

        private bool IsTramRouteEntity(Entity routeEntity)
        {
            if (routeEntity == Entity.Null || !EntityManager.Exists(routeEntity))
                return false;
            if (!EntityManager.HasComponent<PrefabRef>(routeEntity))
                return false;

            Entity prefab = EntityManager.GetComponentData<PrefabRef>(routeEntity).m_Prefab;
            if (prefab == Entity.Null || !EntityManager.HasComponent<TransportLineData>(prefab))
                return false;

            return EntityManager.GetComponentData<TransportLineData>(prefab).m_TransportType == TransportType.Tram;
        }

        private string GetEntityLabel(Entity entity, string fallback)
        {
            if (entity == Entity.Null || !EntityManager.Exists(entity))
                return fallback;

            try
            {
                string rendered = _nameSystem?.GetRenderedLabelName(entity);
                if (!string.IsNullOrWhiteSpace(rendered) && !rendered.StartsWith("Assets."))
                    return rendered.Trim();
            }
            catch
            {
                // Ignore name system lookup exceptions
            }

            if (EntityManager.HasComponent<PrefabRef>(entity))
            {
                string pName = GetPrefabName(EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab);
                if (!string.IsNullOrEmpty(pName))
                    return pName;
            }

            return fallback;
        }

        public string GetDistrictDisplayName(Entity districtEntity)
        {
            if (districtEntity == Entity.Null)
                return ModLocalization.Translate("AutoTramLines.Status.AllCity", "All City");
            return GetEntityLabel(districtEntity, ModLocalization.Format("AutoTramLines.Status.DistrictFallback", "District {0}", districtEntity.Index));
        }

        // --- District Containment Helpers ---

        public bool IsEdgeInDistrict(Entity edgeEntity, Entity districtEntity)
        {
            if (districtEntity == Entity.Null)
                return true;
            if (edgeEntity == Entity.Null || !EntityManager.Exists(edgeEntity))
                return false;

            if (EntityManager.HasComponent<BorderDistrict>(edgeEntity))
            {
                var bd = EntityManager.GetComponentData<BorderDistrict>(edgeEntity);
                if (bd.m_Left == districtEntity || bd.m_Right == districtEntity)
                    return true;
            }

            if (EntityManager.HasComponent<CurrentDistrict>(edgeEntity))
            {
                if (EntityManager.GetComponentData<CurrentDistrict>(edgeEntity).m_District == districtEntity)
                    return true;
            }

            if (EntityManager.HasComponent<Game.Net.Edge>(edgeEntity))
            {
                var edge = EntityManager.GetComponentData<Game.Net.Edge>(edgeEntity);
                if (IsNodeInDistrict(edge.m_Start, districtEntity) || IsNodeInDistrict(edge.m_End, districtEntity))
                    return true;
            }

            if (EntityManager.HasComponent<Curve>(edgeEntity))
            {
                float3 mid = MathUtils.Position(EntityManager.GetComponentData<Curve>(edgeEntity).m_Bezier, 0.5f);
                if (IsPointInDistrict(districtEntity, mid))
                    return true;
            }

            return false;
        }

        private bool IsNodeInDistrict(Entity nodeEntity, Entity districtEntity)
        {
            if (nodeEntity == Entity.Null || !EntityManager.Exists(nodeEntity))
                return false;

            if (EntityManager.HasComponent<CurrentDistrict>(nodeEntity) &&
                EntityManager.GetComponentData<CurrentDistrict>(nodeEntity).m_District == districtEntity)
                return true;

            if (EntityManager.HasComponent<BorderDistrict>(nodeEntity))
            {
                var nbd = EntityManager.GetComponentData<BorderDistrict>(nodeEntity);
                if (nbd.m_Left == districtEntity || nbd.m_Right == districtEntity)
                    return true;
            }

            return false;
        }

        public bool IsPointInDistrict(Entity districtEntity, float3 point)
        {
            if (districtEntity == Entity.Null)
                return true;
            if (!EntityManager.Exists(districtEntity) || !EntityManager.HasBuffer<Game.Areas.Node>(districtEntity))
                return false;

            var nodes = EntityManager.GetBuffer<Game.Areas.Node>(districtEntity);
            if (nodes.Length < 3)
                return false;

            bool inside = false;
            float2 p = point.xz;
            for (int i = 0, j = nodes.Length - 1; i < nodes.Length; j = i++)
            {
                float2 pi = nodes[i].m_Position.xz;
                float2 pj = nodes[j].m_Position.xz;
                bool intersect = ((pi.y > p.y) != (pj.y > p.y)) &&
                                 (p.x < (pj.x - pi.x) * (p.y - pi.y) / ((pj.y - pi.y) + 1e-6f) + pi.x);
                if (intersect)
                    inside = !inside;
            }

            return inside;
        }
    }
}
