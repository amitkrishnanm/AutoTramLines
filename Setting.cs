using System;
using System.Collections.Generic;
using System.Reflection;
using Colossal.IO.AssetDatabase;
using Game.Modding;
using Game.Settings;
using Game.UI;
using Newtonsoft.Json;
using Unity.Entities;

namespace AutoTramLines
{
    [FileLocation(nameof(AutoTramLines))]
    [SettingsUIGroupOrder(kHowToUseGroup, kVersionGroup)]
    [SettingsUIShowGroupName(kHowToUseGroup, kVersionGroup)]
    public class Setting : ModSetting
    {
        public const string kSection = "Main";
        public const string kHowToUseGroup = "HowToUse";
        public const string kVersionGroup = "Version";

        public enum LineColorMode
        {
            PerStation = 0,
            RandomRainbow = 1
        }

        public enum StopDensityMode
        {
            Balanced = 0,
            Dense = 1,
            Ultra = 2,
            Low = 3,
            Custom = 4
        }

        public static string ModVersionString =>
            typeof(Setting).Assembly.GetName().Version?.ToString(3) ?? "1.0.2";

        public Setting(IMod mod) : base(mod)
        {
        }

        [SettingsUISection(kSection, kHowToUseGroup)]
        [SettingsUIMultilineText]
        public string HowToUseInfo => string.Empty;

        [SettingsUISection(kSection, kVersionGroup)]
        public string ModVersionDisplay => ModVersionString;

        [SettingsUIHidden]
        public bool AutoGenerateOnLoad { get; set; } = false;

        /// <summary>
        /// "All" randomly mixes enabled shelter/sign prefabs, "All:{...}" subsets, or single prefab name.
        /// </summary>
        [SettingsUIHidden]
        public string SelectedStopPrefab { get; set; } = "All";

        /// <summary>
        /// "Default" lets tram depots auto-select trams; otherwise comma-separated vehicle prefab names.
        /// </summary>
        [SettingsUIHidden]
        public string SelectedTramVehicles { get; set; } = "Default";

        private int _defaultTicketPrice = 10;

        /// <summary>
        /// Default ticket price applied to tram lines (0 = Free, default 10).
        /// </summary>
        [SettingsUIHidden]
        public int DefaultTicketPrice
        {
            get => _defaultTicketPrice;
            set => _defaultTicketPrice = value < 0 ? 10 : Math.Max(0, value);
        }

        private int _minStopsPerLine = 4;

        [SettingsUIHidden]
        public int MinStopsPerLine
        {
            get => _minStopsPerLine;
            set => _minStopsPerLine = Math.Max(2, value);
        }

        private int _maxStopsPerLine = 22;

        [SettingsUIHidden]
        public int MaxStopsPerLine
        {
            get => _maxStopsPerLine;
            set => _maxStopsPerLine = Math.Max(4, value);
        }

        [SettingsUIHidden]
        public int MaxRouteLength { get; set; } = 15000;

        private LineColorMode _lineColoring = LineColorMode.PerStation;

        [SettingsUIHidden]
        public LineColorMode LineColoring
        {
            get => _lineColoring;
            set
            {
                _lineColoring = value;
                var world = World.DefaultGameObjectInjectionWorld;
                if (world != null)
                {
                    var generator = world.GetExistingSystemManaged<TramLineGenerator>();
                    generator?.UpdatePlanColors(value);
                    AutoTramLinesUISystem.Instance?.SetColorMode(value == LineColorMode.PerStation ? "perStation" : "random");
                }
            }
        }

        private StopDensityMode _stopDensity = StopDensityMode.Balanced;
        private int _targetStopSpacing = 280;

        [SettingsUIHidden]
        public StopDensityMode StopDensity
        {
            get => _stopDensity;
            set
            {
                _stopDensity = value;
                switch (value)
                {
                    case StopDensityMode.Balanced:
                        _targetStopSpacing = 280;
                        break;
                    case StopDensityMode.Dense:
                        _targetStopSpacing = 175;
                        break;
                    case StopDensityMode.Ultra:
                        _targetStopSpacing = 110;
                        break;
                    case StopDensityMode.Low:
                        _targetStopSpacing = 450;
                        break;
                    case StopDensityMode.Custom:
                        break;
                }
                SpacingVersion++;
            }
        }

        [SettingsUIHidden]
        public int TargetStopSpacing
        {
            get => _targetStopSpacing;
            set
            {
                _targetStopSpacing = Math.Max(60, Math.Min(1000, value));
                if (_stopDensity != StopDensityMode.Custom)
                {
                    int expected = _stopDensity switch
                    {
                        StopDensityMode.Balanced => 280,
                        StopDensityMode.Dense => 175,
                        StopDensityMode.Ultra => 110,
                        StopDensityMode.Low => 450,
                        _ => -1
                    };
                    if (_targetStopSpacing != expected)
                    {
                        _stopDensity = StopDensityMode.Custom;
                    }
                }
                SpacingVersion++;
            }
        }

        [SettingsUIHidden]
        public bool SkipDeadEnds { get; set; } = true;

        [SettingsUIHidden]
        public bool AllowTwowayShuttleTermini { get; set; } = true;

        [SettingsUIHidden]
        public bool PreferMedianStops { get; set; } = true;

        [SettingsUIHidden]
        public int DeadEndLengthThreshold { get; set; } = 250;

        [SettingsUIHidden]
        public bool ConnectTransitHubs { get; set; } = false;

        [SettingsUIHidden]
        public bool HighlightDiagnostics { get; set; } = true;

        [JsonIgnore]
        public int SpacingVersion { get; private set; } = 0;

        [JsonIgnore]
        public List<StopModelInfo> DiscoveredStopPrefabs { get; set; } = new List<StopModelInfo>();

        [JsonIgnore]
        public int DiscoveredPrefabsVersion { get; set; } = 0;

        [JsonIgnore]
        public List<TramVehicleInfo> DiscoveredTramVehicles { get; set; } = new List<TramVehicleInfo>();

        [JsonIgnore]
        public int DiscoveredVehiclesVersion { get; set; } = 0;

        public override void SetDefaults()
        {
            AutoGenerateOnLoad = false;
            SelectedStopPrefab = "All";
            SelectedTramVehicles = "Default";
            DefaultTicketPrice = 10;
            MinStopsPerLine = 4;
            MaxStopsPerLine = 22;
            MaxRouteLength = 15000;
            LineColoring = LineColorMode.PerStation;
            StopDensity = StopDensityMode.Balanced;
            TargetStopSpacing = 280;
            SkipDeadEnds = true;
            AllowTwowayShuttleTermini = true;
            PreferMedianStops = true;
            DeadEndLengthThreshold = 250;
            ConnectTransitHubs = false;
            HighlightDiagnostics = true;
        }
    }
}
