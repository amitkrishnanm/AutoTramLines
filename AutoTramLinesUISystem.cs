using System;
using System.Collections.Generic;
using Colossal.Logging;
using Colossal.UI.Binding;
using Game.Areas;
using Game.Common;
using Game.Rendering;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace AutoTramLines
{
    public class DistrictOptionItem
    {
        public int id;
        public string name;
    }

    public partial class AutoTramLinesUISystem : UISystemBase
    {
        private static new readonly ILog log = LogManager.GetLogger($"{nameof(AutoTramLines)}.{nameof(AutoTramLinesUISystem)}");
        private const string kGroup = "autoTramLines";

        public static AutoTramLinesUISystem Instance { get; private set; }
        public static int HoveredRouteId { get; set; } = 0;
        public static int HoveredStopIndex { get; set; } = -1;
        public static int HoveredDiagnosticIndex { get; set; } = -1;

        public bool IsPanelVisible => m_PanelVisible != null && m_PanelVisible.value;

        private ValueBinding<bool> m_PanelVisible;
        private ValueBinding<string> m_PlanStatus;
        private ValueBinding<string> m_PlanJson;
        private ValueBinding<string> m_DiagnosticsJson;
        private ValueBinding<string> m_StatusMessage;
        private ValueBinding<string> m_StopsOnlyStatus;
        private ValueBinding<string> m_CustomizationStatus;
        private ValueBinding<float> m_BuildProgress;
        private ValueBinding<int> m_PlanSeed;
        private ValueBinding<string> m_DistrictsList;
        private ValueBinding<int> m_SelectedDistrict;
        private ValueBinding<string> m_StopModelsJson;
        private ValueBinding<string> m_SelectedStopPrefab;
        private ValueBinding<string> m_TramVehiclesJson;
        private ValueBinding<string> m_SelectedTramVehicles;
        private ValueBinding<int> m_DefaultTicketPrice;
        private ValueBinding<int> m_TicketPriceMin;
        private ValueBinding<int> m_TicketPriceMax;
        private ValueBinding<int> m_TicketPriceGameDefault;
        private ValueBinding<string> m_ColorMode;
        private ValueBinding<string> m_StopDensity;
        private ValueBinding<int> m_TargetStopSpacing;
        private ValueBinding<int> m_MinStopsPerLine;
        private ValueBinding<int> m_MaxStopsPerLine;
        private ValueBinding<int> m_MaxRouteLength;
        private ValueBinding<bool> m_SkipDeadEnds;
        private ValueBinding<bool> m_AllowTwowayTermini;
        private ValueBinding<bool> m_PreferMedianStops;
        private ValueBinding<bool> m_HighlightDiagnostics;
        private ValueBinding<int> m_DeadEndThreshold;
        private ValueBinding<bool> m_ConnectTransitHubs;
        private ValueBinding<bool> m_AutoGenerateOnLoad;
        private ValueBinding<string> m_ModVersion;

        private EntityQuery _districtQuery;
        private TramLineGenerator _generator;
        private int _lastSyncedPlanRevision = -1;
        private int _lastSyncedPrefabVersion = -1;
        private int _lastSyncedVehicleVersion = -1;

        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;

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

            AddBinding(m_PanelVisible = new ValueBinding<bool>(kGroup, "panelVisible", false));
            AddBinding(m_PlanStatus = new ValueBinding<string>(kGroup, "planStatus", "idle"));
            AddBinding(m_PlanJson = new ValueBinding<string>(kGroup, "planJson", "[]"));
            AddBinding(m_DiagnosticsJson = new ValueBinding<string>(kGroup, "diagnosticsJson", "{}"));
            AddBinding(m_StatusMessage = new ValueBinding<string>(kGroup, "statusMessage", ""));
            AddBinding(m_StopsOnlyStatus = new ValueBinding<string>(kGroup, "stopsOnlyStatus", ""));
            AddBinding(m_CustomizationStatus = new ValueBinding<string>(kGroup, "customizationStatus", ""));
            AddBinding(m_BuildProgress = new ValueBinding<float>(kGroup, "buildProgress", 0f));
            AddBinding(m_PlanSeed = new ValueBinding<int>(kGroup, "planSeed", 1));
            AddBinding(m_DistrictsList = new ValueBinding<string>(kGroup, "districtsList", "[]"));
            AddBinding(m_SelectedDistrict = new ValueBinding<int>(kGroup, "selectedDistrict", 0));
            AddBinding(m_StopModelsJson = new ValueBinding<string>(kGroup, "stopModelsJson", "[]"));
            AddBinding(m_SelectedStopPrefab = new ValueBinding<string>(kGroup, "selectedStopPrefab", "All"));
            AddBinding(m_TramVehiclesJson = new ValueBinding<string>(kGroup, "tramVehiclesJson", "[]"));
            AddBinding(m_SelectedTramVehicles = new ValueBinding<string>(kGroup, "selectedTramVehicles", "Default"));
            AddBinding(m_DefaultTicketPrice = new ValueBinding<int>(kGroup, "defaultTicketPrice", 10));
            AddBinding(m_TicketPriceMin = new ValueBinding<int>(kGroup, "ticketPriceMin", 0));
            AddBinding(m_TicketPriceMax = new ValueBinding<int>(kGroup, "ticketPriceMax", 50));
            AddBinding(m_TicketPriceGameDefault = new ValueBinding<int>(kGroup, "ticketPriceGameDefault", 10));
            AddBinding(m_ColorMode = new ValueBinding<string>(kGroup, "colorMode", "perStation"));
            AddBinding(m_StopDensity = new ValueBinding<string>(kGroup, "stopDensity", "Balanced"));
            AddBinding(m_TargetStopSpacing = new ValueBinding<int>(kGroup, "targetStopSpacing", 280));
            AddBinding(m_MinStopsPerLine = new ValueBinding<int>(kGroup, "minStopsPerLine", 4));
            AddBinding(m_MaxStopsPerLine = new ValueBinding<int>(kGroup, "maxStopsPerLine", 22));
            AddBinding(m_MaxRouteLength = new ValueBinding<int>(kGroup, "maxRouteLength", 15000));
            AddBinding(m_SkipDeadEnds = new ValueBinding<bool>(kGroup, "skipDeadEnds", true));
            AddBinding(m_AllowTwowayTermini = new ValueBinding<bool>(kGroup, "allowTwowayTermini", true));
            AddBinding(m_PreferMedianStops = new ValueBinding<bool>(kGroup, "preferMedianStops", true));
            AddBinding(m_HighlightDiagnostics = new ValueBinding<bool>(kGroup, "highlightDiagnostics", true));
            AddBinding(m_DeadEndThreshold = new ValueBinding<int>(kGroup, "deadEndThreshold", 250));
            AddBinding(m_ConnectTransitHubs = new ValueBinding<bool>(kGroup, "connectTransitHubs", false));
            AddBinding(m_AutoGenerateOnLoad = new ValueBinding<bool>(kGroup, "autoGenerateOnLoad", false));
            AddBinding(m_ModVersion = new ValueBinding<string>(kGroup, "modVersion", Setting.ModVersionString));

            // Panel & planner triggers
            AddBinding(new TriggerBinding(kGroup, "togglePanel", OnTogglePanel));
            AddBinding(new TriggerBinding(kGroup, "openPanel", OpenPanel));
            AddBinding(new TriggerBinding(kGroup, "closePanel", ClosePanel));
            AddBinding(new TriggerBinding(kGroup, "calculatePlan", () => OnTriggerCalculatePlan(false)));
            AddBinding(new TriggerBinding(kGroup, "newAlternativePlan", () => OnTriggerCalculatePlan(true)));
            AddBinding(new TriggerBinding(kGroup, "buildPlan", OnBuildPlan));
            AddBinding(new TriggerBinding(kGroup, "discardPlan", OnDiscardPlan));
            AddBinding(new TriggerBinding(kGroup, "refreshDiagnostics", OnRefreshDiagnostics));

            AddBinding(new TriggerBinding<int, bool>(kGroup, "toggleRoute", (routeId, enabled) => GetGenerator()?.ToggleRoute(routeId, enabled)));
            AddBinding(new TriggerBinding<int, string, bool>(kGroup, "toggleStop", (routeId, stopId, enabled) => GetGenerator()?.ToggleStop(routeId, stopId, enabled)));
            AddBinding(new TriggerBinding<int>(kGroup, "hoverRoute", id => HoveredRouteId = id));
            AddBinding(new TriggerBinding<int, int>(kGroup, "hoverStop", (routeId, idx) => { HoveredRouteId = routeId; HoveredStopIndex = idx; }));
            AddBinding(new TriggerBinding<int>(kGroup, "hoverDiagnostic", idx => HoveredDiagnosticIndex = idx));
            AddBinding(new TriggerBinding<float, float, float>(kGroup, "focusPoint", OnFocusPoint));

            // District & standalone stop tools
            AddBinding(new TriggerBinding(kGroup, "refreshDistricts", UpdateDistrictsList));
            AddBinding(new TriggerBinding<int>(kGroup, "setSelectedDistrict", OnSetSelectedDistrict));
            AddBinding(new TriggerBinding(kGroup, "placeStopsOnly", OnPlaceStopsOnly));
            AddBinding(new TriggerBinding(kGroup, "clearUnusedStops", OnClearUnusedStops));
            AddBinding(new TriggerBinding(kGroup, "deleteAllLinesAndStops", () => GetGenerator()?.RequestDeleteAllLinesAndStops()));
            AddBinding(new TriggerBinding(kGroup, "repairBrokenLines", () => GetGenerator()?.RequestRepairBrokenLines()));

            // Settings setters
            AddBinding(new TriggerBinding<string>(kGroup, "setColorMode", OnSetColorMode));
            AddBinding(new TriggerBinding<string>(kGroup, "setStopDensity", OnSetStopDensity));
            AddBinding(new TriggerBinding<int>(kGroup, "setTargetStopSpacing", OnSetTargetStopSpacing));
            AddBinding(new TriggerBinding<int>(kGroup, "setMinStopsPerLine", OnSetMinStopsPerLine));
            AddBinding(new TriggerBinding<int>(kGroup, "setMaxStopsPerLine", OnSetMaxStopsPerLine));
            AddBinding(new TriggerBinding<int>(kGroup, "setMaxRouteLength", OnSetMaxRouteLength));
            AddBinding(new TriggerBinding<bool>(kGroup, "setSkipDeadEnds", v => UpdateSettingBool(s => s.SkipDeadEnds = v, m_SkipDeadEnds, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setAllowTwowayTermini", v => UpdateSettingBool(s => s.AllowTwowayShuttleTermini = v, m_AllowTwowayTermini, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setPreferMedianStops", v => UpdateSettingBool(s => s.PreferMedianStops = v, m_PreferMedianStops, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setHighlightDiagnostics", v => UpdateSettingBool(s => s.HighlightDiagnostics = v, m_HighlightDiagnostics, v)));
            AddBinding(new TriggerBinding<int>(kGroup, "setDeadEndThreshold", OnSetDeadEndThreshold));
            AddBinding(new TriggerBinding<bool>(kGroup, "setConnectTransitHubs", v => UpdateSettingBool(s => s.ConnectTransitHubs = v, m_ConnectTransitHubs, v)));
            AddBinding(new TriggerBinding<bool>(kGroup, "setAutoGenerateOnLoad", v => UpdateSettingBool(s => s.AutoGenerateOnLoad = v, m_AutoGenerateOnLoad, v)));
            AddBinding(new TriggerBinding<string>(kGroup, "setSelectedStopPrefab", OnSetSelectedStopPrefab));
            AddBinding(new TriggerBinding<string>(kGroup, "setSelectedTramVehicles", OnSetSelectedTramVehicles));
            AddBinding(new TriggerBinding<int>(kGroup, "setTicketPrice", OnSetTicketPrice));
            AddBinding(new TriggerBinding(kGroup, "applyTramTypeToExisting", OnApplyTramTypeToExisting));
            AddBinding(new TriggerBinding(kGroup, "applyTicketPriceToExisting", OnApplyTicketPriceToExisting));
            AddBinding(new TriggerBinding(kGroup, "resetSettings", OnResetSettings));

            SyncAllSettingsToUI();
        }

        protected override void OnGameLoaded(Colossal.Serialization.Entities.Context serializationContext)
        {
            base.OnGameLoaded(serializationContext);
            HoveredRouteId = 0;
            HoveredStopIndex = -1;
            HoveredDiagnosticIndex = -1;
            _lastSyncedPlanRevision = -1;
            _lastSyncedPrefabVersion = -1;
            _lastSyncedVehicleVersion = -1;

            m_PanelVisible.Update(false);
            m_PlanStatus.Update("idle");
            m_PlanJson.Update("[]");
            m_DiagnosticsJson.Update("{}");
            m_StatusMessage.Update("");
            m_StopsOnlyStatus.Update("");
            m_CustomizationStatus.Update("");
            m_BuildProgress.Update(0f);
            m_SelectedDistrict.Update(0);

            UpdateDistrictsList();
            SyncAllSettingsToUI();
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();

            var gen = GetGenerator();
            if (gen == null)
                return;

            gen.FlushDeferredEndFrameActions();

            m_PlanStatus.Update(gen.PlanStatus ?? "idle");
            m_StatusMessage.Update(gen.ProgressText ?? "");
            m_StopsOnlyStatus.Update(gen.StopsOnlyStatus ?? "");
            m_CustomizationStatus.Update(gen.CustomizationStatus ?? "");
            m_BuildProgress.Update(gen.ProgressPercent);
            m_PlanSeed.Update(math.max(1, gen.PlanVariantCounter));

            if (_lastSyncedPlanRevision != gen.PlanRevision)
            {
                _lastSyncedPlanRevision = gen.PlanRevision;
                m_PlanJson.Update(JsonConvert.SerializeObject(gen.PlannedRoutes, Formatting.None));
                m_DiagnosticsJson.Update(JsonConvert.SerializeObject(gen.LatestDiagnostics ?? new NetworkHealthSummary(), Formatting.None));
            }

            if (Mod.setting != null)
            {
                if (_lastSyncedPrefabVersion != Mod.setting.DiscoveredPrefabsVersion)
                {
                    _lastSyncedPrefabVersion = Mod.setting.DiscoveredPrefabsVersion;
                    m_StopModelsJson.Update(JsonConvert.SerializeObject(Mod.setting.DiscoveredStopPrefabs, Formatting.None));
                }

                if (_lastSyncedVehicleVersion != Mod.setting.DiscoveredVehiclesVersion)
                {
                    _lastSyncedVehicleVersion = Mod.setting.DiscoveredVehiclesVersion;
                    m_TramVehiclesJson.Update(JsonConvert.SerializeObject(Mod.setting.DiscoveredTramVehicles, Formatting.None));
                }
            }
        }

        private TramLineGenerator GetGenerator() => _generator ??= World.GetExistingSystemManaged<TramLineGenerator>();

        public void SetColorMode(string mode) => m_ColorMode?.Update(mode);

        public void OpenPanel()
        {
            SyncAllSettingsToUI();
            UpdateDistrictsList();
            var gen = GetGenerator();
            if (gen != null)
            {
                gen.UpdateDiscoveredPrefabs();
                gen.RequestRefreshDiagnostics();
                m_TicketPriceMin.Update(gen.TicketPriceMin);
                m_TicketPriceMax.Update(gen.TicketPriceMax);
                m_TicketPriceGameDefault.Update(gen.TicketPriceGameDefault);
            }
            SyncAllSettingsToUI();
            m_PanelVisible.Update(true);
        }

        public void ClosePanel()
        {
            m_PanelVisible.Update(false);
            HoveredRouteId = 0;
            HoveredStopIndex = -1;
            HoveredDiagnosticIndex = -1;
        }

        private void OnTogglePanel()
        {
            if (IsPanelVisible) ClosePanel();
            else OpenPanel();
        }

        private void OnTriggerCalculatePlan(bool incrementVariant)
        {
            var gen = GetGenerator();
            if (gen == null)
                return;

            Entity distEnt = ResolveDistrictEntity(m_SelectedDistrict.value);
            gen.RequestCalculatePlan(distEnt, incrementVariant);
        }

        private void OnBuildPlan() => GetGenerator()?.RequestBuildPlan();
        private void OnDiscardPlan() => GetGenerator()?.RequestDiscardPlan();
        private void OnRefreshDiagnostics() => GetGenerator()?.RequestRefreshDiagnostics();

        private void OnPlaceStopsOnly()
        {
            var gen = GetGenerator();
            if (gen == null) return;
            gen.RequestPlaceStandaloneStops(ResolveDistrictEntity(m_SelectedDistrict.value));
        }

        private void OnClearUnusedStops()
        {
            var gen = GetGenerator();
            if (gen == null) return;
            gen.RequestClearUnusedStops(ResolveDistrictEntity(m_SelectedDistrict.value));
        }

        private void OnApplyTramTypeToExisting()
        {
            var gen = GetGenerator();
            if (gen == null) return;
            gen.RequestApplyTramType(ResolveDistrictEntity(m_SelectedDistrict.value));
        }

        private void OnApplyTicketPriceToExisting()
        {
            var gen = GetGenerator();
            if (gen == null) return;
            gen.RequestApplyTicketPrice(ResolveDistrictEntity(m_SelectedDistrict.value));
        }

        private void OnFocusPoint(float x, float y, float z)
        {
            try
            {
                var cameraSystem = World.GetExistingSystemManaged<CameraUpdateSystem>();
                if (cameraSystem != null && cameraSystem.activeCameraController != null)
                {
                    cameraSystem.activeCameraController.pivot = new float3(x, y, z);
                }
            }
            catch (Exception ex)
            {
                log.Warn($"FocusPoint failed: {ex.Message}");
            }
        }

        public void UpdateDistrictsList()
        {
            var list = new List<DistrictOptionItem>
            {
                new DistrictOptionItem
                {
                    id = 0,
                    name = ModLocalization.Translate("AutoTramLines.UI.District.AllCity", "All City")
                }
            };

            var nameSystem = World.GetExistingSystemManaged<NameSystem>();
            var customDistricts = new List<DistrictOptionItem>();

            using (var entities = _districtQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity d = entities[i];
                    string dName = nameSystem?.GetRenderedLabelName(d);
                    if (string.IsNullOrWhiteSpace(dName))
                        dName = ModLocalization.Format("AutoTramLines.Status.DistrictFallback", "District {0}", d.Index);

                    customDistricts.Add(new DistrictOptionItem { id = d.Index, name = dName.Trim() });
                }
            }

            customDistricts.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            list.AddRange(customDistricts);

            if (m_SelectedDistrict.value != 0 && !list.Exists(d => d.id == m_SelectedDistrict.value))
            {
                m_SelectedDistrict.Update(0);
            }

            m_DistrictsList?.Update(JsonConvert.SerializeObject(list, Formatting.None));
        }

        private Entity ResolveDistrictEntity(int districtId)
        {
            if (districtId <= 0)
                return Entity.Null;

            using var entities = _districtQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                if (entities[i].Index == districtId)
                    return entities[i];
            }
            return Entity.Null;
        }

        private void OnSetSelectedDistrict(int districtId)
        {
            m_SelectedDistrict?.Update(districtId);
        }

        private void OnSetColorMode(string mode)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.LineColoring = string.Equals(mode, "random", StringComparison.OrdinalIgnoreCase)
                ? Setting.LineColorMode.RandomRainbow
                : Setting.LineColorMode.PerStation;
            s.Apply();
            m_ColorMode?.Update(s.LineColoring == Setting.LineColorMode.RandomRainbow ? "random" : "perStation");
        }

        private void OnSetStopDensity(string densityName)
        {
            var s = Mod.setting;
            if (s == null) return;
            if (Enum.TryParse<Setting.StopDensityMode>(densityName, true, out var mode))
            {
                s.StopDensity = mode;
                s.Apply();
                m_StopDensity?.Update(s.StopDensity.ToString());
                m_TargetStopSpacing?.Update(s.TargetStopSpacing);
            }
        }

        private void OnSetTargetStopSpacing(int spacing)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.TargetStopSpacing = math.clamp(spacing, 60, 1000);
            s.Apply();
            m_TargetStopSpacing?.Update(s.TargetStopSpacing);
            m_StopDensity?.Update(s.StopDensity.ToString());
        }

        private void OnSetMinStopsPerLine(int value)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.MinStopsPerLine = math.clamp(value, 2, 30);
            if (s.MaxStopsPerLine < s.MinStopsPerLine)
                s.MaxStopsPerLine = s.MinStopsPerLine;
            s.Apply();
            m_MinStopsPerLine?.Update(s.MinStopsPerLine);
            m_MaxStopsPerLine?.Update(s.MaxStopsPerLine);
        }

        private void OnSetMaxStopsPerLine(int value)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.MaxStopsPerLine = math.clamp(value, math.max(4, s.MinStopsPerLine), 50);
            s.Apply();
            m_MaxStopsPerLine?.Update(s.MaxStopsPerLine);
        }

        private void OnSetMaxRouteLength(int meters)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.MaxRouteLength = math.clamp(meters, 1000, 50000);
            s.Apply();
            m_MaxRouteLength?.Update(s.MaxRouteLength);
        }

        private void OnSetDeadEndThreshold(int meters)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.DeadEndLengthThreshold = math.clamp(meters, 40, 2000);
            s.Apply();
            m_DeadEndThreshold?.Update(s.DeadEndLengthThreshold);
        }

        private void OnSetSelectedStopPrefab(string val)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.SelectedStopPrefab = string.IsNullOrWhiteSpace(val) ? "All" : val;
            s.Apply();
            m_SelectedStopPrefab?.Update(s.SelectedStopPrefab);
        }

        private void OnSetSelectedTramVehicles(string val)
        {
            var s = Mod.setting;
            if (s == null) return;
            s.SelectedTramVehicles = string.IsNullOrWhiteSpace(val) ? "Default" : val;
            s.Apply();
            m_SelectedTramVehicles?.Update(s.SelectedTramVehicles);
        }

        private void OnSetTicketPrice(int price)
        {
            var s = Mod.setting;
            if (s == null) return;
            int maxP = m_TicketPriceMax != null ? m_TicketPriceMax.value : 50;
            s.DefaultTicketPrice = math.clamp(price, 0, math.max(1, maxP));
            s.Apply();
            m_DefaultTicketPrice?.Update(s.DefaultTicketPrice);
        }

        private void OnResetSettings()
        {
            var s = Mod.setting;
            if (s == null) return;
            s.SetDefaults();
            s.Apply();
            SyncAllSettingsToUI();
            var gen = GetGenerator();
            if (gen != null)
            {
                string resetMsg = ModLocalization.Translate("AutoTramLines.Status.SettingsReset", "Settings restored to default values.");
                m_CustomizationStatus?.Update(resetMsg);
            }
        }

        private void UpdateSettingBool(Action<Setting> setter, ValueBinding<bool> binding, bool val)
        {
            var s = Mod.setting;
            if (s == null) return;
            setter(s);
            s.Apply();
            binding?.Update(val);
        }

        private void SyncAllSettingsToUI()
        {
            var s = Mod.setting;
            if (s == null) return;

            m_ModVersion?.Update(Setting.ModVersionString);
            m_ColorMode?.Update(s.LineColoring == Setting.LineColorMode.RandomRainbow ? "random" : "perStation");
            m_StopDensity?.Update(s.StopDensity.ToString());
            m_TargetStopSpacing?.Update(s.TargetStopSpacing);
            m_MinStopsPerLine?.Update(s.MinStopsPerLine);
            m_MaxStopsPerLine?.Update(s.MaxStopsPerLine);
            m_MaxRouteLength?.Update(s.MaxRouteLength);
            m_SkipDeadEnds?.Update(s.SkipDeadEnds);
            m_AllowTwowayTermini?.Update(s.AllowTwowayShuttleTermini);
            m_PreferMedianStops?.Update(s.PreferMedianStops);
            m_HighlightDiagnostics?.Update(s.HighlightDiagnostics);
            m_DeadEndThreshold?.Update(s.DeadEndLengthThreshold);
            m_ConnectTransitHubs?.Update(s.ConnectTransitHubs);
            m_AutoGenerateOnLoad?.Update(s.AutoGenerateOnLoad);
            m_SelectedStopPrefab?.Update(string.IsNullOrWhiteSpace(s.SelectedStopPrefab) ? "All" : s.SelectedStopPrefab);
            m_SelectedTramVehicles?.Update(string.IsNullOrWhiteSpace(s.SelectedTramVehicles) ? "Default" : s.SelectedTramVehicles);
            m_DefaultTicketPrice?.Update(s.DefaultTicketPrice);

            var gen = GetGenerator();
            if (gen != null)
            {
                m_TicketPriceMin?.Update(gen.TicketPriceMin);
                m_TicketPriceMax?.Update(gen.TicketPriceMax);
                m_TicketPriceGameDefault?.Update(gen.TicketPriceGameDefault);
            }

            if (s.DiscoveredStopPrefabs.Count > 0)
                m_StopModelsJson?.Update(JsonConvert.SerializeObject(s.DiscoveredStopPrefabs, Formatting.None));
            if (s.DiscoveredTramVehicles.Count > 0)
                m_TramVehiclesJson?.Update(JsonConvert.SerializeObject(s.DiscoveredTramVehicles, Formatting.None));
        }

        protected override void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
            base.OnDestroy();
        }
    }
}
