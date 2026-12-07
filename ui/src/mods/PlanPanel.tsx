import React, { useState, useMemo, useRef, useEffect } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Icon, Scrollable, Tooltip, ConfirmationDialog, Portal } from "cs2/ui";
import { Checkbox } from "./components/Checkbox";
import { useTranslation } from "./useTranslation";
import styles from "./PlanPanel.module.scss";

interface PlannedStopData {
    StopId: string;
    Name: string;
    Position: { x: number; y: number; z: number };
    TrackEdgeEntityIndex: number;
    HubEntityIndex: number;
    Enabled: boolean;
    IsExisting: boolean;
    PlacementKind: string;
}

interface PlannedRoute {
    RouteId: number;
    Name: string;
    RouteNumber: number;
    ColorHex: string;
    HubName: string;
    LineType: string;
    TotalLengthMeters: number;
    Enabled: boolean;
    Stops: PlannedStopData[];
}

interface DiagnosticItem {
    Kind: string;
    EdgeEntityIndex: number;
    X: number;
    Y: number;
    Z: number;
    Title: string;
    Detail: string;
    LengthMeters: number;
}

interface NetworkHealthSummary {
    TrackEdgeCount: number;
    IslandCount: number;
    ReachableIslandCount: number;
    DisconnectedIslandCount: number;
    TramDepotCount: number;
    TramStationCount: number;
    DeadEndStubCount: number;
    TwowayTerminusCount: number;
    TurningLoopCount: number;
    ExistingStopCount: number;
    ExistingLineCount: number;
    CanPlan: boolean;
    PrimaryWarning: string;
    Diagnostics: DiagnosticItem[];
}

interface DistrictItem {
    id: number;
    name: string;
}

interface StopModelInfo {
    PrefabName: string;
    Title: string;
    Subtitle: string;
    Thumbnail: string;
    IsShelter: boolean;
    IsCustom: boolean;
}

interface TramVehicleInfo {
    PrefabName: string;
    Title: string;
    Thumbnail: string;
    Capacity: number;
    EnergyType: string;
    IsMultipleUnit: boolean;
}

const planStatusBinding = bindValue<string>("autoTramLines", "planStatus", "idle");
const planJsonBinding = bindValue<string>("autoTramLines", "planJson", "[]");
const diagnosticsJsonBinding = bindValue<string>("autoTramLines", "diagnosticsJson", "{}");
const statusMessageBinding = bindValue<string>("autoTramLines", "statusMessage", "");
const stopsOnlyStatusBinding = bindValue<string>("autoTramLines", "stopsOnlyStatus", "");
const customizationStatusBinding = bindValue<string>("autoTramLines", "customizationStatus", "");
const buildProgressBinding = bindValue<number>("autoTramLines", "buildProgress", 0);
const planSeedBinding = bindValue<number>("autoTramLines", "planSeed", 1);
const districtsListBinding = bindValue<string>("autoTramLines", "districtsList", "[]");
const selectedDistrictBinding = bindValue<number>("autoTramLines", "selectedDistrict", 0);
const stopModelsJsonBinding = bindValue<string>("autoTramLines", "stopModelsJson", "[]");
const selectedStopPrefabBinding = bindValue<string>("autoTramLines", "selectedStopPrefab", "All");
const tramVehiclesJsonBinding = bindValue<string>("autoTramLines", "tramVehiclesJson", "[]");
const selectedTramVehiclesBinding = bindValue<string>("autoTramLines", "selectedTramVehicles", "Default");
const ticketPriceBinding = bindValue<number>("autoTramLines", "defaultTicketPrice", 10);
const ticketPriceMinBinding = bindValue<number>("autoTramLines", "ticketPriceMin", 0);
const ticketPriceMaxBinding = bindValue<number>("autoTramLines", "ticketPriceMax", 50);
const colorModeBinding = bindValue<string>("autoTramLines", "colorMode", "perStation");
const stopDensityBinding = bindValue<string>("autoTramLines", "stopDensity", "Balanced");
const targetStopSpacingBinding = bindValue<number>("autoTramLines", "targetStopSpacing", 280);
const minStopsBinding = bindValue<number>("autoTramLines", "minStopsPerLine", 4);
const maxStopsBinding = bindValue<number>("autoTramLines", "maxStopsPerLine", 22);
const maxLengthBinding = bindValue<number>("autoTramLines", "maxRouteLength", 15000);
const skipDeadEndsBinding = bindValue<boolean>("autoTramLines", "skipDeadEnds", true);
const allowTwowayBinding = bindValue<boolean>("autoTramLines", "allowTwowayTermini", true);
const preferMedianBinding = bindValue<boolean>("autoTramLines", "preferMedianStops", true);
const highlightDiagBinding = bindValue<boolean>("autoTramLines", "highlightDiagnostics", true);
const deadEndThresholdBinding = bindValue<number>("autoTramLines", "deadEndThreshold", 250);
const connectHubsBinding = bindValue<boolean>("autoTramLines", "connectTransitHubs", false);
const autoGenLoadBinding = bindValue<boolean>("autoTramLines", "autoGenerateOnLoad", false);
const modVersionBinding = bindValue<string>("autoTramLines", "modVersion", "1.0.3");

interface ToggleSwitchProps {
    checked: boolean;
    onChange: (val: boolean) => void;
}

const ToggleSwitch: React.FC<ToggleSwitchProps> = ({ checked, onChange }) => (
    <button
        type="button"
        className={`${styles.toggleBtn} ${checked ? styles.toggleBtnOn : ""}`}
        onClick={() => onChange(!checked)}
    >
        {checked ? "ON" : "OFF"}
    </button>
);

interface SliderInputProps {
    value: number;
    min: number;
    max: number;
    step: number;
    unit: string;
    multiplier?: number;
    onChange: (val: number) => void;
}

const SliderInput: React.FC<SliderInputProps> = ({
    value,
    min,
    max,
    step,
    unit,
    multiplier = 1,
    onChange
}) => {
    const displayValue = multiplier !== 1 ? (value * multiplier).toFixed(1) : String(value);
    const [textValue, setTextValue] = useState<string>(displayValue);
    const [isFocused, setIsFocused] = useState(false);

    useEffect(() => {
        if (!isFocused) {
            setTextValue(multiplier !== 1 ? (value * multiplier).toFixed(1) : String(value));
        }
    }, [value, isFocused, multiplier]);

    const span = Math.max(1, max - min);
    const percentage = Math.max(0, Math.min(100, ((value - min) / span) * 100));

    const handleTrackMouseDown = (e: React.MouseEvent<HTMLDivElement>) => {
        const track = e.currentTarget.getBoundingClientRect();
        const updateFromPos = (clientX: number) => {
            const ratio = Math.max(0, Math.min(1, (clientX - track.left) / Math.max(1, track.width)));
            const raw = min + ratio * (max - min);
            const stepped = Math.round(raw / step) * step;
            onChange(Math.max(min, Math.min(max, stepped)));
        };

        updateFromPos(e.clientX);
        const onMouseMove = (ev: MouseEvent) => updateFromPos(ev.clientX);
        const onMouseUp = () => {
            window.removeEventListener("mousemove", onMouseMove);
            window.removeEventListener("mouseup", onMouseUp);
        };
        window.addEventListener("mousemove", onMouseMove);
        window.addEventListener("mouseup", onMouseUp);
    };

    const handleInputCommit = () => {
        setIsFocused(false);
        const num = parseFloat(textValue);
        if (!isNaN(num)) {
            const actualVal = multiplier !== 1 ? num / multiplier : num;
            const stepped = Math.round(actualVal / step) * step;
            const clamped = Math.max(min, Math.min(max, stepped));
            onChange(clamped);
            setTextValue(multiplier !== 1 ? (clamped * multiplier).toFixed(1) : String(clamped));
        } else {
            setTextValue(displayValue);
        }
    };

    return (
        <div className={styles.sliderControlContainer}>
            <button
                type="button"
                className={styles.stepBtn}
                onClick={() => onChange(Math.max(min, value - step))}
            >
                -
            </button>
            <div className={styles.sliderTrack} onMouseDown={handleTrackMouseDown}>
                <div className={styles.sliderFill} style={{ width: `${percentage}%` }} />
                <div className={styles.sliderThumb} style={{ left: `${percentage}%` }} />
            </div>
            <button
                type="button"
                className={styles.stepBtn}
                onClick={() => onChange(Math.min(max, value + step))}
            >
                +
            </button>
            <div className={styles.sliderInputBox}>
                <input
                    type="text"
                    className={styles.numericTextInput}
                    value={textValue}
                    onFocus={() => setIsFocused(true)}
                    onChange={(e) => setTextValue(e.target.value)}
                    onBlur={handleInputCommit}
                    onKeyDown={(e) => {
                        if (e.key === "Enter") handleInputCommit();
                    }}
                />
                <span className={styles.unitLabel}>{unit}</span>
            </div>
        </div>
    );
};

interface DistrictDropdownProps {
    districts: DistrictItem[];
    selectedId: number;
    onSelect: (id: number) => void;
    t: (key: string, fallback: string, ...args: Array<string | number>) => string;
}

const DistrictDropdown: React.FC<DistrictDropdownProps> = ({ districts, selectedId, onSelect, t }) => {
    const [isOpen, setIsOpen] = useState(false);
    const toggleRef = useRef<HTMLButtonElement | null>(null);
    const [menuPos, setMenuPos] = useState<{
        top?: number;
        bottom?: number;
        left: number;
        width: number;
        maxHeight: number;
    } | null>(null);

    const validList = Array.isArray(districts) && districts.length > 0
        ? districts
        : [{ id: 0, name: t("District.AllCity", "All City") }];
    const current = validList.find(d => d && d.id === selectedId) || validList[0];

    const handleToggle = (e: React.MouseEvent) => {
        e.stopPropagation();
        if (isOpen) {
            setIsOpen(false);
            return;
        }
        trigger("autoTramLines", "refreshDistricts");

        const rect = toggleRef.current?.getBoundingClientRect();
        if (rect) {
            const spaceBelow = window.innerHeight - rect.bottom - 12;
            const spaceAbove = rect.top - 12;
            const openDown = spaceBelow >= 160 || spaceBelow >= spaceAbove;
            const maxHeight = Math.min(260, Math.max(100, openDown ? spaceBelow : spaceAbove));

            setMenuPos({
                left: rect.left,
                width: Math.max(rect.width, 190),
                maxHeight,
                ...(openDown
                    ? { top: rect.bottom + 4 }
                    : { bottom: window.innerHeight - rect.top + 4 })
            });
        }
        setIsOpen(true);
    };

    return (
        <div className={styles.dropdownContainer}>
            <button ref={toggleRef} type="button" className={styles.dropdownToggle} onClick={handleToggle}>
                <span className={styles.dropdownValue}>{current ? current.name : t("District.AllCity", "All City")}</span>
                <Icon
                    src="Media/Glyphs/FilledArrowRight.svg"
                    className={`${styles.dropdownArrow} ${isOpen ? styles.dropdownArrowOpen : ""}`}
                    tinted={true}
                />
            </button>
            {isOpen && (
                <Portal>
                    <div
                        className={styles.dropdownBackdrop}
                        onClick={(e) => {
                            e.stopPropagation();
                            setIsOpen(false);
                        }}
                    />
                    <div
                        className={styles.dropdownMenu}
                        style={menuPos ? {
                            left: `${menuPos.left}px`,
                            width: `${menuPos.width}px`,
                            maxHeight: `${menuPos.maxHeight}px`,
                            ...(menuPos.top !== undefined ? { top: `${menuPos.top}px` } : { bottom: `${menuPos.bottom}px` })
                        } : undefined}
                        onClick={(e) => e.stopPropagation()}
                    >
                        <Scrollable
                            vertical
                            trackVisibility="scrollable"
                            className={styles.dropdownScrollable}
                            style={menuPos ? { maxHeight: `${Math.max(80, menuPos.maxHeight - 8)}px` } : undefined}
                        >
                            <div className={styles.dropdownList}>
                                {validList.map(d => (
                                    <button
                                        key={d.id}
                                        type="button"
                                        className={`${styles.dropdownItem} ${d.id === selectedId ? styles.dropdownItemActive : ""}`}
                                        onClick={(e) => {
                                            e.stopPropagation();
                                            onSelect(d.id);
                                            setIsOpen(false);
                                        }}
                                    >
                                        <span className={styles.dropdownItemLabel}>{d.name}</span>
                                        {d.id === selectedId && (
                                            <Icon src="Media/Glyphs/Checkmark.svg" className={styles.dropdownCheckIcon} tinted={true} />
                                        )}
                                    </button>
                                ))}
                            </div>
                        </Scrollable>
                    </div>
                </Portal>
            )}
        </div>
    );
};

class ErrorBoundary extends React.Component<{ children: React.ReactNode; t: any }, { hasError: boolean; errorMsg: string }> {
    constructor(props: any) {
        super(props);
        this.state = { hasError: false, errorMsg: "" };
    }
    static getDerivedStateFromError(error: any) {
        return { hasError: true, errorMsg: error?.message || "Unexpected UI error" };
    }
    render() {
        if (this.state.hasError) {
            return (
                <div style={{ padding: "16rem", color: "#fecaca" }}>
                    <div style={{ fontWeight: 700, marginBottom: "8rem" }}>{this.props.t("Error.Title", "UI Render Error")}</div>
                    <div style={{ fontSize: "12rem", marginBottom: "10rem" }}>{this.state.errorMsg}</div>
                    <button
                        type="button"
                        className={styles.secondaryBtn}
                        onClick={() => this.setState({ hasError: false, errorMsg: "" })}
                    >
                        {this.props.t("Error.Retry", "Retry")}
                    </button>
                </div>
            );
        }
        return this.props.children;
    }
}

export const PlanPanel: React.FC<{ onClose: () => void }> = ({ onClose }) => {
    const t = useTranslation();

    const planStatus = useValue(planStatusBinding);
    const planJson = useValue(planJsonBinding);
    const diagnosticsJson = useValue(diagnosticsJsonBinding);
    const statusMessage = useValue(statusMessageBinding);
    const stopsOnlyStatus = useValue(stopsOnlyStatusBinding);
    const customizationStatus = useValue(customizationStatusBinding);
    const buildProgress = useValue(buildProgressBinding);
    const planSeed = useValue(planSeedBinding);
    const districtsJson = useValue(districtsListBinding);
    const selectedDistrict = useValue(selectedDistrictBinding);
    const stopModelsJson = useValue(stopModelsJsonBinding);
    const selectedStopPrefab = useValue(selectedStopPrefabBinding);
    const tramVehiclesJson = useValue(tramVehiclesJsonBinding);
    const selectedTramVehicles = useValue(selectedTramVehiclesBinding);
    const ticketPrice = useValue(ticketPriceBinding);
    const ticketPriceMin = useValue(ticketPriceMinBinding);
    const ticketPriceMax = useValue(ticketPriceMaxBinding);
    const colorMode = useValue(colorModeBinding);
    const stopDensity = useValue(stopDensityBinding);
    const targetStopSpacing = useValue(targetStopSpacingBinding);
    const minStops = useValue(minStopsBinding);
    const maxStops = useValue(maxStopsBinding);
    const maxLength = useValue(maxLengthBinding);
    const skipDeadEnds = useValue(skipDeadEndsBinding);
    const allowTwoway = useValue(allowTwowayBinding);
    const preferMedian = useValue(preferMedianBinding);
    const highlightDiag = useValue(highlightDiagBinding);
    const deadEndThreshold = useValue(deadEndThresholdBinding);
    const connectHubs = useValue(connectHubsBinding);
    const autoGenLoad = useValue(autoGenLoadBinding);
    const modVersion = useValue(modVersionBinding);

    const [activeTab, setActiveTab] = useState<"lines" | "stops" | "settings">("lines");
    const [expandedRoutes, setExpandedRoutes] = useState<Record<number, boolean>>({});
    const [diagExpanded, setDiagExpanded] = useState(true);
    const [confirmModal, setConfirmModal] = useState<{ title: string; msg: string; action: () => void } | null>(null);

    // Draggable window coordinates
    const [pos, setPos] = useState<{ x: number; y: number }>(() => ({
        x: Math.max(40, window.innerWidth - 600),
        y: 88
    }));
    const draggingRef = useRef<{ startX: number; startY: number; origX: number; origY: number } | null>(null);

    useEffect(() => {
        const onMouseMove = (e: MouseEvent) => {
            if (!draggingRef.current) return;
            const dx = e.clientX - draggingRef.current.startX;
            const dy = e.clientY - draggingRef.current.startY;
            setPos({
                x: Math.max(10, Math.min(window.innerWidth - 220, draggingRef.current.origX + dx)),
                y: Math.max(10, Math.min(window.innerHeight - 100, draggingRef.current.origY + dy))
            });
        };
        const onMouseUp = () => {
            draggingRef.current = null;
        };
        window.addEventListener("mousemove", onMouseMove);
        window.addEventListener("mouseup", onMouseUp);
        return () => {
            window.removeEventListener("mousemove", onMouseMove);
            window.removeEventListener("mouseup", onMouseUp);
        };
    }, []);

    useEffect(() => {
        const kick = () => window.dispatchEvent(new Event("resize"));
        const raf = requestAnimationFrame(kick);
        const timer = setTimeout(kick, 60);
        return () => {
            cancelAnimationFrame(raf);
            clearTimeout(timer);
        };
    }, [activeTab, planJson, stopModelsJson, tramVehiclesJson, diagExpanded]);

    const routes = useMemo<PlannedRoute[]>(() => {
        try {
            const parsed = JSON.parse(planJson || "[]");
            return Array.isArray(parsed) ? parsed : [];
        } catch {
            return [];
        }
    }, [planJson]);

    const diagnostics = useMemo<NetworkHealthSummary | null>(() => {
        try {
            const parsed = JSON.parse(diagnosticsJson || "{}");
            return parsed && typeof parsed.TrackEdgeCount === "number" ? parsed : null;
        } catch {
            return null;
        }
    }, [diagnosticsJson]);

    const districts = useMemo<DistrictItem[]>(() => {
        try {
            const parsed = JSON.parse(districtsJson || "[]");
            return Array.isArray(parsed) ? parsed : [];
        } catch {
            return [];
        }
    }, [districtsJson]);

    const stopModels = useMemo<StopModelInfo[]>(() => {
        try {
            const parsed = JSON.parse(stopModelsJson || "[]");
            return Array.isArray(parsed) ? parsed : [];
        } catch {
            return [];
        }
    }, [stopModelsJson]);

    const tramVehicles = useMemo<TramVehicleInfo[]>(() => {
        try {
            const parsed = JSON.parse(tramVehiclesJson || "[]");
            return Array.isArray(parsed) ? parsed : [];
        } catch {
            return [];
        }
    }, [tramVehiclesJson]);

    const selectedDistrictName = useMemo(() => {
        const match = districts.find(d => d.id === selectedDistrict);
        return match ? match.name : t("District.AllCity", "All City");
    }, [districts, selectedDistrict, t]);

    const stats = useMemo(() => {
        let enabledRoutes = 0;
        let enabledStops = 0;
        let totalMeters = 0;
        for (const r of routes) {
            if (r.Enabled) {
                enabledRoutes++;
                totalMeters += r.TotalLengthMeters || 0;
                for (const s of r.Stops || []) {
                    if (s.Enabled) enabledStops++;
                }
            }
        }
        return {
            lines: enabledRoutes,
            stops: enabledStops,
            km: (totalMeters / 1000).toFixed(1)
        };
    }, [routes]);

    const isBusy = planStatus === "planning" || planStatus === "building";

    const stopModelSummary = useMemo(() => {
        if (!selectedStopPrefab || selectedStopPrefab === "All") {
            return t("Prefab.AllSelectedMix", "All Selected (Random Mix)");
        }
        const names = selectedStopPrefab.replace(/^All:/i, "").replace(/^\{|\}$/g, "").split(",").filter(Boolean);
        if (names.length === 1) {
            const found = stopModels.find(m => m.PrefabName === names[0]);
            return found ? found.Title : names[0];
        }
        return t("Prefab.CountActiveMix", "{0} of {1} Active (Random Mix)", names.length, Math.max(names.length, stopModels.length));
    }, [selectedStopPrefab, stopModels, t]);

    const selectedVehicleNames = useMemo(() => {
        if (!selectedTramVehicles || selectedTramVehicles === "Default") return [] as string[];
        return selectedTramVehicles.split(",").map(s => s.trim()).filter(Boolean);
    }, [selectedTramVehicles]);

    const fleetSummaryLabel = useMemo(() => {
        if (selectedVehicleNames.length === 0) return t("Fleet.TramType.Auto", "Auto (Depot Default)");
        if (selectedVehicleNames.length === 1) {
            const v = tramVehicles.find(x => x.PrefabName === selectedVehicleNames[0]);
            return v ? v.Title : selectedVehicleNames[0];
        }
        return t("Fleet.TramType.CountSelected", "{0} Models Selected", selectedVehicleNames.length);
    }, [selectedVehicleNames, tramVehicles, t]);

    const selectedStopSet = useMemo(() => {
        if (!selectedStopPrefab || selectedStopPrefab === "All") {
            return new Set(stopModels.map(m => m.PrefabName));
        }
        const parts = selectedStopPrefab.replace(/^All:/i, "").replace(/^\{|\}$/g, "").split(",").map(s => s.trim()).filter(Boolean);
        return new Set(parts);
    }, [selectedStopPrefab, stopModels]);

    const toggleStopModelOption = (prefabName: string) => {
        const next = new Set(selectedStopSet);
        if (next.has(prefabName)) {
            if (next.size <= 1) return;
            next.delete(prefabName);
        } else {
            next.add(prefabName);
        }
        if (next.size >= stopModels.length) {
            trigger("autoTramLines", "setSelectedStopPrefab", "All");
        } else {
            trigger("autoTramLines", "setSelectedStopPrefab", Array.from(next).join(","));
        }
    };

    const toggleTramVehicleOption = (prefabName: string) => {
        const next = new Set(selectedVehicleNames);
        if (next.has(prefabName)) {
            next.delete(prefabName);
        } else {
            next.add(prefabName);
        }
        if (next.size === 0) {
            trigger("autoTramLines", "setSelectedTramVehicles", "Default");
        } else {
            trigger("autoTramLines", "setSelectedTramVehicles", Array.from(next).join(","));
        }
    };

    const selectStopModelKind = (sheltersOnly: boolean) => {
        const matches = stopModels.filter(m => m.IsShelter === sheltersOnly).map(m => m.PrefabName);
        if (matches.length === 0) return;
        if (matches.length >= stopModels.length) {
            trigger("autoTramLines", "setSelectedStopPrefab", "All");
        } else {
            trigger("autoTramLines", "setSelectedStopPrefab", matches.join(","));
        }
    };

    const ticketPriceSummary = ticketPrice === 0 ? t("Fleet.Price.Free", "Free ($0)") : `$${ticketPrice}`;

    const spacingPresets = [110, 175, 280, 450, 700, 1000];
    const deadEndPresets = [100, 200, 250, 400, 600];
    const routeLengthPresets = [5000, 10000, 15000, 20000, 30000];
    const ticketPricePresets = useMemo(() => {
        const maxP = Math.max(1, ticketPriceMax);
        return [0, 5, 8, 10, 15, 20].filter(p => p <= maxP);
    }, [ticketPriceMax]);

    const renderFleetSummaryBanner = () => (
        <div className={styles.settingsHintBanner}>
            <div className={styles.settingsHintLeft}>
                <div className={styles.settingsHintBadge}>
                    <Icon src="Media/Game/Icons/Tram.svg" className={styles.settingsHintIcon} />
                </div>
                <div className={styles.settingsHintTexts}>
                    <span className={styles.settingsHintTitle}>{t("Fleet.SummaryTitle", "Tram Vehicle & Ticket Price")}</span>
                    <span className={styles.settingsHintDesc}>
                        {t("Fleet.SummaryDesc", "Tram: {0} · Ticket: {1}", fleetSummaryLabel, ticketPriceSummary)}
                    </span>
                </div>
            </div>
            <button type="button" className={styles.secondaryBtn} onClick={() => setActiveTab("settings")}>
                <Icon src="Media/Glyphs/Gear.svg" className={styles.maintBtnIcon} tinted={true} />
                <span>{t("Fleet.ConfigureBtn", "Configure")}</span>
            </button>
        </div>
    );

    const renderTramVehicleGrid = () => (
        <div className={styles.prefabGrid}>
            <div
                key="Default"
                className={`${styles.prefabCard} ${selectedVehicleNames.length === 0 ? styles.prefabActive : ""}`}
                onClick={() => trigger("autoTramLines", "setSelectedTramVehicles", "Default")}
            >
                <div className={styles.prefabThumbnail}>
                    <div className={styles.prefabLogoWrapper}>
                        <Icon src="Media/Game/Icons/Tram.svg" className={styles.prefabLogoIcon} />
                    </div>
                    <div className={`${styles.prefabCheckBadge} ${selectedVehicleNames.length === 0 ? styles.prefabCheckBadgeChecked : ""}`}>
                        {selectedVehicleNames.length === 0 && <Icon src="Media/Glyphs/Checkmark.svg" className={styles.prefabCheckIcon} tinted={true} />}
                    </div>
                </div>
                <div className={styles.prefabInfo}>
                    <span className={styles.prefabName}>{t("Fleet.TramType.Auto", "Auto (Depot Default)")}</span>
                    <span className={styles.prefabSubtitle}>{t("Fleet.TramType.AutoDesc", "Depots choose")}</span>
                </div>
                <span className={`${styles.prefabTag} ${selectedVehicleNames.length === 0 ? styles.prefabTagActive : ""}`}>
                    {selectedVehicleNames.length === 0 ? t("Prefab.Active", "Active") : "Default"}
                </span>
            </div>
            {tramVehicles.map(v => {
                const active = selectedVehicleNames.includes(v.PrefabName);
                const useImg = v.Thumbnail && (v.Thumbnail.startsWith("thumbnail://") || v.Thumbnail.startsWith("data:") || v.Thumbnail.endsWith(".png"));
                const energyText = v.EnergyType === "Fuel"
                    ? t("Fleet.TramType.Fuel", "Fuel")
                    : t("Fleet.TramType.Electric", "Electric");
                return (
                    <div
                        key={v.PrefabName}
                        className={`${styles.prefabCard} ${active ? styles.prefabActive : ""}`}
                        onClick={() => toggleTramVehicleOption(v.PrefabName)}
                    >
                        <div className={styles.prefabThumbnail}>
                            {useImg ? (
                                <img src={v.Thumbnail} className={styles.prefabModelImg} alt={v.Title} />
                            ) : (
                                <div className={styles.prefabLogoWrapper}>
                                    <Icon src={v.Thumbnail || "Media/Game/Icons/Tram.svg"} className={styles.prefabLogoIcon} />
                                </div>
                            )}
                            <div className={`${styles.prefabCheckBadge} ${active ? styles.prefabCheckBadgeChecked : ""}`}>
                                {active && <Icon src="Media/Glyphs/Checkmark.svg" className={styles.prefabCheckIcon} tinted={true} />}
                            </div>
                        </div>
                        <div className={styles.prefabInfo}>
                            <span className={styles.prefabName}>{v.Title}</span>
                            <span className={styles.prefabSubtitle}>{t("Fleet.TramType.CapacityEnergy", "{0} pax · {1}", v.Capacity, energyText)}</span>
                        </div>
                        <span className={`${styles.prefabTag} ${active ? styles.prefabTagActive : ""}`}>
                            {active ? t("Prefab.Active", "Active") : v.PrefabName}
                        </span>
                    </div>
                );
            })}
        </div>
    );

    const renderStopModelsCard = () => (
        <div className={styles.card}>
            <div className={styles.prefabSectionHeader}>
                <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "4rem" }}>
                    <span className={styles.cardTitle}>{t("Prefab.Models", "Tram Stop Models")}</span>
                    <span className={styles.prefabCounterBadge}>{stopModelSummary}</span>
                </div>
                <div className={styles.prefabQuickActions}>
                    <button type="button" className={styles.prefabQuickBtn} onClick={() => selectStopModelKind(true)}>
                        {t("Prefab.SheltersOnly", "Shelters")}
                    </button>
                    <button type="button" className={styles.prefabQuickBtn} onClick={() => selectStopModelKind(false)}>
                        {t("Prefab.SignsOnly", "Signs")}
                    </button>
                    <button
                        type="button"
                        className={styles.prefabQuickBtn}
                        onClick={() => trigger("autoTramLines", "setSelectedStopPrefab", "All")}
                        disabled={stopModels.length > 0 && selectedStopSet.size >= stopModels.length}
                    >
                        {t("Prefab.SelectAll", "Select All")}
                    </button>
                </div>
            </div>
            <div className={styles.hint}>{t("Prefab.Desc", "Select which tram stop models to spawn. Multiple selections will be mixed along routes.")}</div>
            <div className={styles.prefabGrid}>
                {stopModels.map(m => {
                    const active = selectedStopSet.has(m.PrefabName);
                    const useImg = m.Thumbnail && (m.Thumbnail.startsWith("thumbnail://") || m.Thumbnail.startsWith("data:") || m.Thumbnail.endsWith(".png"));
                    return (
                        <div
                            key={m.PrefabName}
                            className={`${styles.prefabCard} ${active ? styles.prefabActive : ""}`}
                            onClick={() => toggleStopModelOption(m.PrefabName)}
                        >
                            <div className={styles.prefabThumbnail}>
                                {useImg ? (
                                    <img src={m.Thumbnail} className={styles.prefabModelImg} alt={m.Title} />
                                ) : (
                                    <div className={styles.prefabLogoWrapper}>
                                        <Icon src={m.Thumbnail || "Media/Game/Icons/TramStop.svg"} className={styles.prefabLogoIcon} />
                                    </div>
                                )}
                                <div className={`${styles.prefabCheckBadge} ${active ? styles.prefabCheckBadgeChecked : ""}`}>
                                    {active && <Icon src="Media/Glyphs/Checkmark.svg" className={styles.prefabCheckIcon} tinted={true} />}
                                </div>
                            </div>
                            <div className={styles.prefabInfo}>
                                <span className={styles.prefabName}>{m.Title}</span>
                                <span className={styles.prefabSubtitle}>{m.Subtitle}</span>
                            </div>
                            <span className={`${styles.prefabTag} ${active ? styles.prefabTagActive : (m.IsCustom ? styles.prefabTagCustom : "")}`}>
                                {active ? t("Prefab.Active", "Active") : m.PrefabName}
                            </span>
                        </div>
                    );
                })}
            </div>
        </div>
    );

    const renderStopDensityAndRulesCard = (isStopsTab: boolean) => (
        <div className={styles.card}>
            <div className={styles.cardTitle}>
                {isStopsTab
                    ? t("Stops.DensityGroup", "Stop Density & Spacing")
                    : t("Settings.Defaults", "Default Stop Placement & Spacing")}
            </div>

            <div className={styles.settingRow}>
                <div className={styles.settingTextCol}>
                    <span className={styles.settingLabel}>
                        {isStopsTab ? t("Stops.Density", "Stop Density") : t("Settings.Density", "Tram Stop Density")}
                    </span>
                    <span className={styles.hint}>
                        {isStopsTab
                            ? t("Stops.Density.Desc", "Corridor placement frequency along tram tracks.")
                            : t("Settings.Density.Desc", "Preset stop spacing or custom target distance along tracks.")}
                    </span>
                </div>
                <div className={styles.presetRow}>
                    {(["Balanced", "Dense", "Ultra", "Low", "Custom"] as const).map(mode => (
                        <button
                            key={mode}
                            type="button"
                            className={`${styles.presetBtn} ${stopDensity === mode ? styles.presetBtnActive : ""}`}
                            onClick={() => trigger("autoTramLines", "setStopDensity", mode)}
                        >
                            {t(`Density.${mode}`, mode)}
                        </button>
                    ))}
                </div>
            </div>

            <div className={styles.sliderRow}>
                <div className={styles.settingTextCol}>
                    <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "6rem" }}>
                        <span className={styles.settingLabel}>{t("Spacing.Title", "Target Stop Spacing")}</span>
                        <span className={styles.prefabCounterBadge}>{targetStopSpacing} m</span>
                    </div>
                    <span className={styles.hint}>
                        {isStopsTab
                            ? t("Stops.Spacing.Desc", "Spacing interval between tram stops along track corridors.")
                            : t("Settings.Spacing.Desc", "Distance between tram stops along rail corridors.")}
                    </span>
                </div>
                <SliderInput
                    value={targetStopSpacing || 280}
                    min={60}
                    max={1000}
                    step={10}
                    unit="m"
                    onChange={(val) => trigger("autoTramLines", "setTargetStopSpacing", val)}
                />
                <div className={styles.presetGroup}>
                    {spacingPresets.map(dist => (
                        <button
                            key={dist}
                            type="button"
                            className={`${styles.presetChipBtn} ${targetStopSpacing === dist ? styles.presetChipActive : ""}`}
                            onClick={() => trigger("autoTramLines", "setTargetStopSpacing", dist)}
                        >
                            {dist}m
                        </button>
                    ))}
                </div>
            </div>

            <div className={styles.settingRow}>
                <div className={styles.settingTextCol}>
                    <span className={styles.labelStrong}>{t("Settings.PreferMedian", "Prefer Median Platforms")}</span>
                    <span className={styles.labelHint}>{t("Settings.PreferMedian.Desc", "Prefer center median platforms on divided streets when wide enough; otherwise use outer sidewalks.")}</span>
                </div>
                <ToggleSwitch
                    checked={preferMedian}
                    onChange={(v) => trigger("autoTramLines", "setPreferMedianStops", v)}
                />
            </div>

            <div className={styles.settingRow}>
                <div className={styles.settingTextCol}>
                    <span className={styles.labelStrong}>{t("DeadEnd.Title", "Trim & Skip Double-Track Dead Ends")}</span>
                    <span className={styles.labelHint}>
                        {isStopsTab
                            ? t("Stops.DeadEnd.Desc", "Skip short double-track dead-end stubs without turning loops during standalone stop placement.")
                            : t("Settings.DeadEnd.Desc", "Trim unreachable double-track dead-end stubs that cannot reverse without a loop.")}
                    </span>
                </div>
                <ToggleSwitch
                    checked={skipDeadEnds}
                    onChange={(v) => trigger("autoTramLines", "setSkipDeadEnds", v)}
                />
            </div>

            {skipDeadEnds && (
                <div className={styles.sliderRow}>
                    <div className={styles.settingTextCol}>
                        <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "6rem" }}>
                            <span className={styles.settingLabel}>{t("DeadEnd.Threshold", "Long Dead-End Threshold")}</span>
                            <span className={styles.prefabCounterBadge}>{deadEndThreshold} m</span>
                        </div>
                        <span className={styles.hint}>{t("DeadEnd.Threshold.Desc", "Allow standalone stops on double-track dead-end corridors exceeding this length (e.g., while awaiting a loop).")}</span>
                    </div>
                    <SliderInput
                        value={deadEndThreshold || 250}
                        min={40}
                        max={2000}
                        step={25}
                        unit="m"
                        onChange={(val) => trigger("autoTramLines", "setDeadEndThreshold", val)}
                    />
                    <div className={styles.presetGroup}>
                        {deadEndPresets.map(dist => (
                            <button
                                key={dist}
                                type="button"
                                className={`${styles.presetChipBtn} ${deadEndThreshold === dist ? styles.presetChipActive : ""}`}
                                onClick={() => trigger("autoTramLines", "setDeadEndThreshold", dist)}
                            >
                                {dist}m
                            </button>
                        ))}
                    </div>
                </div>
            )}
        </div>
    );

    const lineTypeLabel = (lineType: string) => {
        if (lineType === "Pendulum") return t("Route.Type.Pendulum", "Shuttle");
        if (lineType === "HubShuttle") return t("Route.Type.HubShuttle", "Hub Express");
        return t("Route.Type.Loop", "Loop");
    };

    return (
        <>
            <div
                className={styles.panel}
                style={{ left: `${pos.x}px`, top: `${pos.y}px` }}
            >
                <div
                    className={styles.header}
                    onMouseDown={(e) => {
                        if (e.button !== 0 || (e.target as HTMLElement).closest("button")) return;
                        draggingRef.current = {
                            startX: e.clientX,
                            startY: e.clientY,
                            origX: pos.x,
                            origY: pos.y
                        };
                    }}
                >
                    <div className={styles.headerTitleGroup}>
                        <Icon src="Media/Game/Icons/Tram.svg" className={styles.headerIcon} />
                        <span className={styles.headerText}>{t("Header.Title", "Auto Tram Lines")}</span>
                        <span className={styles.versionTag}>v{modVersion}</span>
                        {planStatus === "ready" && (
                            <span className={styles.badge}>{t("Header.Variant", "Variant #{0}", planSeed)}</span>
                        )}
                    </div>
                    <button type="button" className={styles.closeBtn} onClick={onClose}>
                        ×
                    </button>
                </div>
                <ErrorBoundary t={t}>
                <div className={styles.tabBar}>
                    <button
                        type="button"
                        className={`${styles.tabBtn} ${activeTab === "lines" ? styles.tabBtnActive : ""}`}
                        onClick={() => setActiveTab("lines")}
                    >
                        {t("Tab.Lines", "Lines")}
                    </button>
                    <button
                        type="button"
                        className={`${styles.tabBtn} ${activeTab === "stops" ? styles.tabBtnActive : ""}`}
                        onClick={() => setActiveTab("stops")}
                    >
                        {t("Tab.Stops", "Stops")}
                    </button>
                    <button
                        type="button"
                        className={`${styles.tabBtn} ${activeTab === "settings" ? styles.tabBtnActive : ""}`}
                        onClick={() => setActiveTab("settings")}
                    >
                        {t("Tab.Settings", "Settings")}
                    </button>
                </div>

                <div className={styles.content}>
                    {activeTab === "lines" && (
                        <>
                            {/* Network / Plan Stats Strip (AutoMailBoxes style) */}
                            <div className={styles.statsRow}>
                                <div className={styles.statCard}>
                                    <span className={`${styles.statValue} ${styles.statInfo}`}>
                                        {routes.length > 0 ? stats.lines : (diagnostics?.ExistingLineCount ?? 0)}
                                    </span>
                                    <span className={styles.statLabel}>
                                        {routes.length > 0 ? t("Stats.SelectedLines", "Selected Lines") : t("Stats.ExistingLines", "Active Lines")}
                                    </span>
                                </div>
                                <div className={styles.statCard}>
                                    <span className={`${styles.statValue} ${routes.length > 0 ? styles.statGood : ""}`}>
                                        {routes.length > 0 ? stats.stops : (diagnostics?.ExistingStopCount ?? 0)}
                                    </span>
                                    <span className={styles.statLabel}>
                                        {routes.length > 0 ? t("Stats.ActiveStops", "Active Stops") : t("Stats.ExistingStops", "Tram Stops")}
                                    </span>
                                </div>
                                <div className={styles.statCard}>
                                    <span className={`${styles.statValue} ${routes.length === 0 && (diagnostics?.TramDepotCount ?? 0) > 0 ? styles.statGood : routes.length === 0 ? styles.statWarn : ""}`}>
                                        {routes.length > 0 ? t("Stats.DistanceKm", "{0} km", stats.km) : (diagnostics?.TramDepotCount ?? 0)}
                                    </span>
                                    <span className={styles.statLabel}>
                                        {routes.length > 0 ? t("Stats.Coverage", "Track Length") : t("Stats.Depots", "Depots")}
                                    </span>
                                </div>
                                <div className={styles.statCard}>
                                    <span className={`${styles.statValue} ${(diagnostics?.DeadEndStubCount ?? 0) === 0 && (diagnostics?.DisconnectedIslandCount ?? 0) === 0 ? styles.statGood : styles.statWarn}`}>
                                        {(diagnostics?.DeadEndStubCount ?? 0) + (diagnostics?.DisconnectedIslandCount ?? 0)}
                                    </span>
                                    <span className={styles.statLabel}>
                                        {t("Stats.Issues", "Issues")}
                                    </span>
                                </div>
                            </div>

                            <div className={styles.section}>
                                <div className={styles.fieldRow}>
                                    <div className={styles.settingTextCol}>
                                        <span className={styles.fieldLabel}>{t("District.Label", "District Area Scope")}</span>
                                        <span className={styles.hint}>
                                            {routes.length > 0
                                                ? t("District.Hint.Current", "Currently scoped district for planned tram lines")
                                                : t("District.Hint.Plan", "Choose a specific district to plan tram lines for, or plan citywide")}
                                        </span>
                                    </div>
                                    <DistrictDropdown
                                        districts={districts}
                                        selectedId={selectedDistrict}
                                        onSelect={(id) => trigger("autoTramLines", "setSelectedDistrict", id)}
                                        t={t}
                                    />
                                </div>

                                <div className={styles.actionsRow}>
                                    {routes.length === 0 ? (
                                        <Tooltip tooltip={t("Plan.Calculate", "Calculate Tram Plan")}>
                                            <button
                                                type="button"
                                                className={`${styles.primaryBtn} ${styles.btnFlex}`}
                                                disabled={isBusy}
                                                onClick={() => trigger("autoTramLines", "calculatePlan")}
                                            >
                                                {planStatus === "planning"
                                                    ? t("Action.Planning", "Planning...")
                                                    : t("Plan.Calculate", "Calculate Tram Plan")}
                                            </button>
                                        </Tooltip>
                                    ) : (
                                        <>
                                            <Tooltip tooltip={t("Action.NewPlan.Tooltip", "Calculate an alternative layout with different loop and shuttle pairings")}>
                                                <button
                                                    type="button"
                                                    className={`${styles.secondaryBtn} ${styles.btnFlex}`}
                                                    disabled={isBusy}
                                                    onClick={() => trigger("autoTramLines", "newAlternativePlan")}
                                                >
                                                    {t("Action.NewPlan", "New Plan")}
                                                </button>
                                            </Tooltip>
                                            <Tooltip tooltip={t("Action.Discard.Tooltip", "Discard current plan without placing any stops or lines")}>
                                                <button
                                                    type="button"
                                                    className={`${styles.secondaryBtn} ${styles.btnFlex}`}
                                                    disabled={isBusy}
                                                    onClick={() => trigger("autoTramLines", "discardPlan")}
                                                >
                                                    {t("Action.Discard", "Discard")}
                                                </button>
                                            </Tooltip>
                                            <Tooltip tooltip={t("Action.Build.Tooltip", "Construct only the enabled tram lines and checked stops")}>
                                                <button
                                                    type="button"
                                                    className={`${styles.successBtn} ${styles.btnBuildFlex}`}
                                                    disabled={isBusy || stats.lines === 0}
                                                    onClick={() => trigger("autoTramLines", "buildPlan")}
                                                >
                                                    {planStatus === "building"
                                                        ? t("Action.Building", "Building...")
                                                        : t("Action.BuildSelected", "Build Selected ({0})", stats.lines)}
                                                </button>
                                            </Tooltip>
                                        </>
                                    )}
                                </div>
                            </div>

                            {renderFleetSummaryBanner()}

                            {isBusy && (
                                <div className={styles.progressTrack}>
                                    <div className={styles.progressFill} style={{ width: `${Math.round(buildProgress * 100)}%` }} />
                                </div>
                            )}

                            {statusMessage && (
                                <div className={`${styles.statusBanner} ${diagnostics && !diagnostics.CanPlan ? styles.warnBanner : ""}`}>
                                    {statusMessage}
                                </div>
                            )}

                            <Scrollable vertical trackVisibility="always" key="lines-scroll" className={styles.scrollArea}>
                                <div className={styles.scrollInner}>
                                    {diagnostics && (
                                        <div className={styles.healthCard}>
                                            <div className={styles.healthHeader} onClick={() => setDiagExpanded(!diagExpanded)}>
                                                <span className={styles.healthMeta}>
                                                    {t("Diagnostics.HeaderStatus", "Track Network Health ({0} · {1} {2})",
                                                        diagnostics.TrackEdgeCount === 0
                                                            ? t("Diagnostics.NoTracks", "No tram tracks")
                                                            : (diagnostics.IslandCount <= 1 && diagnostics.DisconnectedIslandCount === 0)
                                                            ? t("Diagnostics.Connected", "Connected")
                                                            : t("Diagnostics.SeparateNetworks", "{0} separate networks", diagnostics.IslandCount),
                                                        diagnostics.TramDepotCount,
                                                        diagnostics.TramDepotCount === 1 ? t("Diagnostics.DepotSingular", "depot") : t("Diagnostics.DepotPlural", "depots"))}
                                                </span>
                                                <div className={styles.rowStart}>
                                                    {diagnostics.DeadEndStubCount === 0 && diagnostics.DisconnectedIslandCount === 0 && diagnostics.CanPlan && (
                                                        <span className={styles.diagPillGood}>OK</span>
                                                    )}
                                                    {diagnostics.DisconnectedIslandCount > 0 && (
                                                        <span className={styles.diagPillErr}>{diagnostics.DisconnectedIslandCount} {t("Diagnostics.IslandBadge", "Disconnected Area")}</span>
                                                    )}
                                                    {diagnostics.DeadEndStubCount > 0 && (
                                                        <span className={styles.diagPillWarn}>{diagnostics.DeadEndStubCount} {t("Diagnostics.DeadEndBadge", "Dead-End Stub")}</span>
                                                    )}
                                                </div>
                                            </div>

                                            {diagExpanded && diagnostics.Diagnostics && diagnostics.Diagnostics.length > 0 && (
                                                <div className={styles.diagList}>
                                                    {diagnostics.Diagnostics.map((item, idx) => (
                                                        <Tooltip key={`${item.Kind}_${idx}`} tooltip={t("Diagnostics.Focus", "Focus camera on issue")}>
                                                            <div
                                                                className={styles.diagItem}
                                                                onMouseEnter={() => trigger("autoTramLines", "hoverDiagnostic", idx)}
                                                                onMouseLeave={() => trigger("autoTramLines", "hoverDiagnostic", -1)}
                                                                onClick={() => trigger("autoTramLines", "focusPoint", item.X, item.Y, item.Z)}
                                                            >
                                                                <div>
                                                                    <div className={styles.diagItemTitle}>{item.Title}</div>
                                                                    <div className={styles.diagItemDetail}>{item.Detail}</div>
                                                                </div>
                                                                <span className={item.Kind === "DisconnectedIsland" ? styles.diagPillErr : styles.diagPillWarn}>
                                                                    {item.Kind === "DisconnectedIsland"
                                                                        ? t("Diagnostics.IslandBadge", "Disconnected Area")
                                                                        : t("Diagnostics.DeadEndBadge", "Dead-End Stub")}
                                                                </span>
                                                            </div>
                                                        </Tooltip>
                                                    ))}
                                                </div>
                                            )}

                                            {diagExpanded && diagnostics.CanPlan && (!diagnostics.Diagnostics || diagnostics.Diagnostics.length === 0) && (
                                                <div className={styles.hint}>
                                                    {t("Diagnostics.NoIssues", "All built tram tracks connect to an operational Tram Depot with valid turnarounds.")}
                                                </div>
                                            )}
                                        </div>
                                    )}

                                    {routes.length > 0 ? (
                                        <>
                                            {routes.map(route => {
                                                const isExpanded = !!expandedRoutes[route.RouteId];
                                                const lenKm = ((route.TotalLengthMeters || 0) / 1000).toFixed(1);
                                                return (
                                                    <div
                                                        key={route.RouteId}
                                                        className={styles.routeCard}
                                                        onMouseEnter={() => trigger("autoTramLines", "hoverRoute", route.RouteId)}
                                                        onMouseLeave={() => {
                                                            trigger("autoTramLines", "hoverRoute", 0);
                                                            trigger("autoTramLines", "hoverStop", 0, -1);
                                                        }}
                                                    >
                                                        <div
                                                            className={styles.routeHeader}
                                                            onClick={() => setExpandedRoutes(prev => ({ ...prev, [route.RouteId]: !prev[route.RouteId] }))}
                                                        >
                                                            <Checkbox
                                                                isChecked={route.Enabled}
                                                                onValueToggle={(val) => trigger("autoTramLines", "toggleRoute", route.RouteId, val)}
                                                            />
                                                            <div className={styles.colorDot} style={{ backgroundColor: route.ColorHex }} />
                                                            <div style={{ flex: 1 }}>
                                                                <div className={styles.routeName}>{route.Name}</div>
                                                                <div className={styles.routeSub}>
                                                                    {t("Route.Summary", "{0} stops · {1} km · {2}", route.Stops.length, lenKm, lineTypeLabel(route.LineType))}
                                                                </div>
                                                            </div>
                                                            <span className={styles.typeChip}>{lineTypeLabel(route.LineType)}</span>
                                                            <Icon
                                                                src="Media/Glyphs/FilledArrowRight.svg"
                                                                className={`${styles.dropdownArrow} ${isExpanded ? styles.dropdownArrowOpen : ""}`}
                                                                tinted={true}
                                                            />
                                                        </div>

                                                        {isExpanded && (
                                                            <div className={styles.stopList}>
                                                                {route.Stops.map((st, idx) => (
                                                                    <Tooltip key={st.StopId} tooltip={t("Stop.Focus", "Center camera on stop")}>
                                                                        <div
                                                                            className={styles.stopRow}
                                                                            onMouseEnter={() => trigger("autoTramLines", "hoverStop", route.RouteId, idx)}
                                                                            onMouseLeave={() => trigger("autoTramLines", "hoverStop", route.RouteId, -1)}
                                                                            onClick={() => trigger("autoTramLines", "focusPoint", st.Position.x, st.Position.y, st.Position.z)}
                                                                        >
                                                                            <Checkbox
                                                                                isChecked={st.Enabled}
                                                                                onValueToggle={(val) => trigger("autoTramLines", "toggleStop", route.RouteId, st.StopId, val)}
                                                                            />
                                                                            <span className={styles.stopName}>{idx + 1}. {st.Name}</span>
                                                                            {st.PlacementKind === "Median" && (
                                                                                <span className={`${styles.stopTag} ${styles.stopTagMedian}`}>{t("Stop.Median", "Median")}</span>
                                                                            )}
                                                                            {st.PlacementKind === "Station" && (
                                                                                <span className={`${styles.stopTag} ${styles.stopTagStation}`}>{t("Stop.Terminal", "Station")}</span>
                                                                            )}
                                                                            {st.IsExisting && (
                                                                                <span className={styles.stopTag}>{t("Stop.Existing", "Existing")}</span>
                                                                            )}
                                                                        </div>
                                                                    </Tooltip>
                                                                ))}
                                                            </div>
                                                        )}
                                                    </div>
                                                );
                                            })}
                                        </>
                                    ) : (
                                        <>
                                            <div className={styles.card}>
                                                <div className={styles.cardTitle}>{t("Plan.None.Title", "No Active Tram Plan")}</div>
                                                <div className={styles.hint}>
                                                    {t("Plan.None.Desc", "Select a district scope and click below to scan your existing tram tracks and preview proposed lines before building.")}
                                                </div>
                                            </div>
                                            <div className={styles.settingsHintBanner}>
                                                <div className={styles.settingsHintLeft}>
                                                    <div className={styles.settingsHintBadge}>
                                                        <Icon src="Media/Game/Icons/TramStop.svg" className={styles.settingsHintIcon} />
                                                    </div>
                                                    <div className={styles.settingsHintTexts}>
                                                        <span className={styles.settingsHintTitle}>{t("Plan.StopsOnly.Title", "Need Tram Stops Only?")}</span>
                                                        <span className={styles.settingsHintDesc}>{t("Plan.StopsOnly.Desc", "Switch to the Stops tab to place tram stops without automated routes.")}</span>
                                                    </div>
                                                </div>
                                                <button type="button" className={styles.secondaryBtn} onClick={() => setActiveTab("stops")}>
                                                    <Icon src="Media/Game/Icons/TramStop.svg" className={styles.maintBtnIcon} />
                                                    <span>{t("Plan.StopsOnly.Button", "Stops Tab")}</span>
                                                </button>
                                            </div>
                                        </>
                                    )}
                                </div>
                            </Scrollable>
                        </>
                    )}

                    {activeTab === "stops" && (
                        <Scrollable vertical trackVisibility="always" key="stops-scroll" className={styles.scrollArea}>
                            <div className={styles.scrollInner}>
                                <div className={styles.infoBanner}>
                                    <Icon src="Media/Game/Icons/TramStop.svg" className={styles.headerIcon} />
                                    <span>
                                        {t("Stops.Banner", "Generate tram stops along existing tram tracks and tram-enabled roads without drawing routes. Place stops across your district and assign lines manually whenever you are ready.")}
                                    </span>
                                </div>

                                <div className={styles.section}>
                                    <div className={styles.cardTitle}>{t("Stops.TargetDistrict", "Target District / Area")}</div>
                                    <div className={styles.fieldRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.fieldLabel}>{t("District.Label", "District Area Scope")}</span>
                                            <span className={styles.hint}>{t("District.Hint.Stops", "Scope tram stop placement and cleanup to a specific district or citywide")}</span>
                                        </div>
                                        <DistrictDropdown
                                            districts={districts}
                                            selectedId={selectedDistrict}
                                            onSelect={(id) => trigger("autoTramLines", "setSelectedDistrict", id)}
                                            t={t}
                                        />
                                    </div>
                                </div>

                                {renderStopDensityAndRulesCard(true)}

                                {renderStopModelsCard()}

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Stops.Actions", "Stops Generator Actions")}</div>
                                    <div className={styles.actionGrid}>
                                        <div className={styles.actionCard}>
                                            <div className={styles.actionCardLeft}>
                                                <div className={`${styles.actionBadge} ${styles.actionBadgeScan}`}>
                                                    <Icon src="Media/Game/Icons/TramStop.svg" className={styles.actionBadgeIcon} />
                                                </div>
                                                <div className={styles.actionCardTexts}>
                                                    <span className={styles.actionCardTitle}>{t("Stops.Place.Title", "Place Tram Stops in Area")}</span>
                                                    <span className={styles.actionCardDesc}>{t("Stops.Place.Desc", "Place median or curbside tram stops along existing tram tracks in {0} without creating lines.", selectedDistrictName)}</span>
                                                </div>
                                            </div>
                                            <button
                                                type="button"
                                                className={`${styles.maintBtn} ${styles.scanBtn}`}
                                                onClick={() => trigger("autoTramLines", "placeStopsOnly")}
                                            >
                                                <Icon src="Media/Game/Icons/TramStop.svg" className={styles.maintBtnIcon} />
                                                <span>{t("Stops.Place.Button", "Place Stops")}</span>
                                            </button>
                                        </div>

                                        <div className={styles.actionCard}>
                                            <div className={styles.actionCardLeft}>
                                                <div className={`${styles.actionBadge} ${styles.actionBadgeDelete}`}>
                                                    <Icon src="Media/Glyphs/Trash.svg" className={styles.actionBadgeIcon} tinted={true} />
                                                </div>
                                                <div className={styles.actionCardTexts}>
                                                    <span className={styles.actionCardTitle}>{t("Stops.Clear.Title", "Clear Unused Tram Stops")}</span>
                                                    <span className={styles.actionCardDesc}>{t("Stops.Clear.Desc", "Remove orphaned trackside tram stops in {0} that have no active tram lines.", selectedDistrictName)}</span>
                                                </div>
                                            </div>
                                            <button
                                                type="button"
                                                className={`${styles.maintBtn} ${styles.deleteBtn}`}
                                                onClick={() => setConfirmModal({
                                                    title: t("Stops.Clear.ConfirmTitle", "Clear Unused Tram Stops"),
                                                    msg: t("Stops.Clear.ConfirmMsg", "Remove all roadside and trackside tram stops in \"{0}\" that are not currently assigned to any tram line? Tram stations and depots will be preserved.", selectedDistrictName),
                                                    action: () => trigger("autoTramLines", "clearUnusedStops")
                                                })}
                                            >
                                                <Icon src="Media/Glyphs/Trash.svg" className={styles.maintBtnIcon} tinted={true} />
                                                <span>{t("Stops.Clear.Button", "Clear Unused")}</span>
                                            </button>
                                        </div>
                                    </div>
                                </div>

                                {stopsOnlyStatus && <div className={styles.successBanner}>{stopsOnlyStatus}</div>}
                            </div>
                        </Scrollable>
                    )}

                    {activeTab === "settings" && (
                        <Scrollable vertical trackVisibility="always" key="settings-scroll" className={styles.scrollArea}>
                            <div className={styles.scrollInner}>
                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Fleet.GroupTitle", "Tram Vehicle & Ticket Price")}</div>

                                    <div className={styles.prefabSectionHeader}>
                                        <div className={styles.settingTextCol}>
                                            <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "6rem" }}>
                                                <span className={styles.settingLabel}>{t("Fleet.TramType.Title", "Tram Vehicle Type")}</span>
                                                <span className={styles.prefabCounterBadge}>{fleetSummaryLabel}</span>
                                            </div>
                                            <span className={styles.hint}>{t("Fleet.TramType.Desc", "Select tram models for new lines, or apply to existing lines.")}</span>
                                        </div>
                                        <div className={styles.prefabQuickActions}>
                                            <button
                                                type="button"
                                                className={styles.prefabQuickBtn}
                                                onClick={() => trigger("autoTramLines", "setSelectedTramVehicles", "Default")}
                                                disabled={selectedVehicleNames.length === 0}
                                            >
                                                {t("Fleet.TramType.ResetAuto", "Auto")}
                                            </button>
                                        </div>
                                    </div>
                                    {renderTramVehicleGrid()}

                                    <div className={styles.sliderRow}>
                                        <div className={styles.settingTextCol}>
                                            <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "6rem" }}>
                                                <span className={styles.settingLabel}>{t("Fleet.Price.Title", "Ticket Price")}</span>
                                                <span className={styles.prefabCounterBadge}>{ticketPriceSummary}</span>
                                            </div>
                                            <span className={styles.hint}>{t("Fleet.Price.Desc", "Default fare for new lines, or apply to existing lines.")}</span>
                                        </div>
                                        <SliderInput
                                            value={Math.max(0, ticketPrice)}
                                            min={0}
                                            max={Math.max(1, ticketPriceMax)}
                                            step={1}
                                            unit="$"
                                            onChange={(val) => trigger("autoTramLines", "setTicketPrice", val)}
                                        />
                                        <div className={styles.presetGroup}>
                                            {ticketPricePresets.map(price => (
                                                <button
                                                    key={price}
                                                    type="button"
                                                    className={`${styles.presetChipBtn} ${ticketPrice === price ? styles.presetChipActive : ""}`}
                                                    onClick={() => trigger("autoTramLines", "setTicketPrice", price)}
                                                >
                                                    {price === 0 ? t("Fleet.Price.Free", "Free ($0)") : `$${price}`}
                                                </button>
                                            ))}
                                        </div>
                                    </div>

                                    <div className={styles.fieldRow} style={{ marginTop: "4rem" }}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.fieldLabel}>{t("District.Label", "District Area Scope")}</span>
                                            <span className={styles.hint}>{t("Fleet.DistrictHint", "Target district for bulk updates")}</span>
                                        </div>
                                        <DistrictDropdown
                                            districts={districts}
                                            selectedId={selectedDistrict}
                                            onSelect={(id) => trigger("autoTramLines", "setSelectedDistrict", id)}
                                            t={t}
                                        />
                                    </div>

                                    <div className={styles.actionGrid}>
                                        <div className={styles.actionCard}>
                                            <div className={styles.actionCardLeft}>
                                                <div className={`${styles.actionBadge} ${styles.actionBadgeScan}`}>
                                                    <Icon src="Media/Game/Icons/Tram.svg" className={styles.actionBadgeIcon} />
                                                </div>
                                                <div className={styles.actionCardTexts}>
                                                    <span className={styles.actionCardTitle}>{t("Fleet.ApplyTram.Title", "Apply Tram Type to Existing Lines")}</span>
                                                    <span className={styles.actionCardDesc}>{t("Fleet.ApplyTram.Desc", "Update active tram lines in {0} to {1}.", selectedDistrictName, fleetSummaryLabel)}</span>
                                                </div>
                                            </div>
                                            <button
                                                type="button"
                                                className={`${styles.maintBtn} ${styles.scanBtn}`}
                                                onClick={() => setConfirmModal({
                                                    title: t("Fleet.ApplyTram.ConfirmTitle", "Apply Tram Type to Existing Lines"),
                                                    msg: t("Fleet.ApplyTram.ConfirmMsg", "Switch active tram lines in \"{0}\" to \"{1}\"?", selectedDistrictName, fleetSummaryLabel),
                                                    action: () => trigger("autoTramLines", "applyTramTypeToExisting")
                                                })}
                                            >
                                                <Icon src="Media/Game/Icons/Tram.svg" className={styles.maintBtnIcon} />
                                                <span>{t("Fleet.Apply.Button", "Apply")}</span>
                                            </button>
                                        </div>

                                        <div className={styles.actionCard}>
                                            <div className={styles.actionCardLeft}>
                                                <div className={`${styles.actionBadge} ${styles.actionBadgeRepair}`}>
                                                    <Icon src="Media/Glyphs/Checkmark.svg" className={styles.actionBadgeIcon} tinted={true} />
                                                </div>
                                                <div className={styles.actionCardTexts}>
                                                    <span className={styles.actionCardTitle}>{t("Fleet.ApplyPrice.Title", "Apply Ticket Price to Existing Lines")}</span>
                                                    <span className={styles.actionCardDesc}>{t("Fleet.ApplyPrice.Desc", "Set fare to {0} on active tram lines in {1}.", ticketPriceSummary, selectedDistrictName)}</span>
                                                </div>
                                            </div>
                                            <button
                                                type="button"
                                                className={`${styles.maintBtn} ${styles.repairBtn}`}
                                                onClick={() => trigger("autoTramLines", "applyTicketPriceToExisting")}
                                            >
                                                <Icon src="Media/Glyphs/Checkmark.svg" className={styles.maintBtnIcon} tinted={true} />
                                                <span>{t("Fleet.Apply.Button", "Apply")}</span>
                                            </button>
                                        </div>
                                    </div>

                                    {customizationStatus && <div className={styles.successBanner}>{customizationStatus}</div>}
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Settings.Appearance", "Line Appearance & Color")}</div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.ColorScheme", "Line Color Scheme")}</span>
                                            <span className={styles.hint}>{t("Settings.ColorScheme.Desc", "Per Station groups routes by depot or hub. Random assigns vivid distinct colors.")}</span>
                                        </div>
                                        <div className={styles.presetRow}>
                                            <button
                                                type="button"
                                                className={`${styles.presetBtn} ${colorMode === "perStation" ? styles.presetBtnActive : ""}`}
                                                onClick={() => trigger("autoTramLines", "setColorMode", "perStation")}
                                            >
                                                {t("Settings.Color.PerStation", "Per Station")}
                                            </button>
                                            <button
                                                type="button"
                                                className={`${styles.presetBtn} ${colorMode === "random" ? styles.presetBtnActive : ""}`}
                                                onClick={() => trigger("autoTramLines", "setColorMode", "random")}
                                            >
                                                {t("Settings.Color.Random", "Random Rainbow")}
                                            </button>
                                        </div>
                                    </div>
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Settings.Sizing", "Route & Line Sizing")}</div>

                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.labelStrong}>{t("Settings.ConnectHubs", "Connect Transit Hubs")}</span>
                                            <span className={styles.labelHint}>{t("Settings.ConnectHubs.Desc", "Generate dedicated tram express lines linking major tram stations and intermodal hubs.")}</span>
                                        </div>
                                        <ToggleSwitch checked={connectHubs} onChange={(v) => trigger("autoTramLines", "setConnectTransitHubs", v)} />
                                    </div>

                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.labelStrong}>{t("Settings.AllowTwoway", "Allow Single-Track Termini")}</span>
                                            <span className={styles.labelHint}>{t("Settings.AllowTwoway.Desc", "Enable out-and-back pendulum shuttle lines that reverse at two-way single-track termini.")}</span>
                                        </div>
                                        <ToggleSwitch checked={allowTwoway} onChange={(v) => trigger("autoTramLines", "setAllowTwowayTermini", v)} />
                                    </div>

                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.labelStrong}>{t("Settings.MinStops", "Minimum Stops Per Line")}</span>
                                            <span className={styles.labelHint}>{t("Settings.MinStops.Desc", "Minimum stops required to form a valid tram route (2–30).")}</span>
                                        </div>
                                        <div className={styles.stepperControl}>
                                            <button
                                                type="button"
                                                className={styles.stepBtn}
                                                onClick={() => trigger("autoTramLines", "setMinStopsPerLine", Math.max(2, minStops - 1))}
                                            >
                                                -
                                            </button>
                                            <div className={styles.stepperValue}>{minStops}</div>
                                            <button
                                                type="button"
                                                className={styles.stepBtn}
                                                onClick={() => trigger("autoTramLines", "setMinStopsPerLine", Math.min(30, minStops + 1))}
                                            >
                                                +
                                            </button>
                                        </div>
                                    </div>

                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.labelStrong}>{t("Settings.MaxStops", "Maximum Stops Per Line")}</span>
                                            <span className={styles.labelHint}>{t("Settings.MaxStops.Desc", "Maximum stops on a single tram route before closing loop or returning (4–50).")}</span>
                                        </div>
                                        <div className={styles.stepperControl}>
                                            <button
                                                type="button"
                                                className={styles.stepBtn}
                                                onClick={() => trigger("autoTramLines", "setMaxStopsPerLine", Math.max(Math.max(4, minStops), maxStops - 1))}
                                            >
                                                -
                                            </button>
                                            <div className={styles.stepperValue}>{maxStops}</div>
                                            <button
                                                type="button"
                                                className={styles.stepBtn}
                                                onClick={() => trigger("autoTramLines", "setMaxStopsPerLine", Math.min(50, maxStops + 1))}
                                            >
                                                +
                                            </button>
                                        </div>
                                    </div>

                                    <div className={styles.sliderRow}>
                                        <div className={styles.settingTextCol}>
                                            <div className={styles.rowStart} style={{ flexWrap: "wrap", gap: "6rem" }}>
                                                <span className={styles.settingLabel}>{t("Settings.MaxLength", "Maximum Route Length")}</span>
                                                <span className={styles.prefabCounterBadge}>{(maxLength / 1000).toFixed(1)} km</span>
                                            </div>
                                            <span className={styles.hint}>{t("Settings.MaxLength.Desc", "Maximum total route length. Loops exceeding this length are split into smaller routes.")}</span>
                                        </div>
                                        <SliderInput
                                            value={maxLength || 15000}
                                            min={1000}
                                            max={50000}
                                            step={500}
                                            unit="km"
                                            multiplier={0.001}
                                            onChange={(val) => trigger("autoTramLines", "setMaxRouteLength", val)}
                                        />
                                        <div className={styles.presetGroup}>
                                            {routeLengthPresets.map(dist => (
                                                <button
                                                    key={dist}
                                                    type="button"
                                                    className={`${styles.presetChipBtn} ${maxLength === dist ? styles.presetChipActive : ""}`}
                                                    onClick={() => trigger("autoTramLines", "setMaxRouteLength", dist)}
                                                >
                                                    {dist / 1000} km
                                                </button>
                                            ))}
                                        </div>
                                    </div>
                                </div>

                                {renderStopDensityAndRulesCard(false)}

                                {renderStopModelsCard()}

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Settings.Automation", "Diagnostics & Automation")}</div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.labelStrong}>{t("Settings.HighlightDiag", "Highlight Track Diagnostics in 3D")}</span>
                                            <span className={styles.labelHint}>{t("Settings.HighlightDiag.Desc", "Draw warning rings on disconnected track areas and dead-end stubs without loops.")}</span>
                                        </div>
                                        <ToggleSwitch checked={highlightDiag} onChange={(v) => trigger("autoTramLines", "setHighlightDiagnostics", v)} />
                                    </div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.labelStrong}>{t("Settings.AutoGenerate", "Auto-Generate on City Load")}</span>
                                            <span className={styles.labelHint}>{t("Settings.AutoGenerate.Desc", "Automatically calculate a tram plan preview after loading a city.")}</span>
                                        </div>
                                        <ToggleSwitch checked={autoGenLoad} onChange={(v) => trigger("autoTramLines", "setAutoGenerateOnLoad", v)} />
                                    </div>
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Settings.Maintenance", "Network Maintenance & Tools")}</div>
                                    <div className={styles.actionGrid}>
                                        <div className={styles.actionCard}>
                                            <div className={styles.actionCardLeft}>
                                                <div className={`${styles.actionBadge} ${styles.actionBadgeRepair}`}>
                                                    <Icon src="Media/Glyphs/Gear.svg" className={styles.actionBadgeIcon} tinted={true} />
                                                </div>
                                                <div className={styles.actionCardTexts}>
                                                    <span className={styles.actionCardTitle}>{t("Settings.Repair.Title", "Repair Broken Tram Lines")}</span>
                                                    <span className={styles.actionCardDesc}>{t("Settings.Repair.Desc", "Re-evaluate pathfinding failures and nudge conflicted trackside stops.")}</span>
                                                </div>
                                            </div>
                                            <button
                                                type="button"
                                                className={`${styles.maintBtn} ${styles.repairBtn}`}
                                                onClick={() => setConfirmModal({
                                                    title: t("Settings.Repair.Title", "Repair Broken Tram Lines"),
                                                    msg: t("Settings.Repair.ConfirmMsg", "This will scan all tram lines, adjust problematic stop positions that failed pathfinding, and re-calculate route paths. Continue?"),
                                                    action: () => trigger("autoTramLines", "repairBrokenLines")
                                                })}
                                            >
                                                <Icon src="Media/Glyphs/Gear.svg" className={styles.maintBtnIcon} tinted={true} />
                                                <span>{t("Settings.Repair.Button", "Repair")}</span>
                                            </button>
                                        </div>

                                        <div className={styles.actionCard}>
                                            <div className={styles.actionCardLeft}>
                                                <div className={`${styles.actionBadge} ${styles.actionBadgeNeutral}`}>
                                                    <Icon src="Media/Glyphs/Gear.svg" className={styles.actionBadgeIcon} tinted={true} />
                                                </div>
                                                <div className={styles.actionCardTexts}>
                                                    <span className={styles.actionCardTitle}>{t("Settings.ResetBtn", "Restore Defaults")}</span>
                                                    <span className={styles.actionCardDesc}>{t("Settings.ResetConfirmMsg", "Reset all Auto Tram Lines spacing, sizing, vehicle, and platform preferences back to default values?")}</span>
                                                </div>
                                            </div>
                                            <button
                                                type="button"
                                                className={`${styles.maintBtn} ${styles.secondaryMaintBtn}`}
                                                onClick={() => setConfirmModal({
                                                    title: t("Settings.ResetConfirmTitle", "Restore Default Settings"),
                                                    msg: t("Settings.ResetConfirmMsg", "Reset all Auto Tram Lines spacing, sizing, vehicle, and platform preferences back to default values?"),
                                                    action: () => trigger("autoTramLines", "resetSettings")
                                                })}
                                            >
                                                <Icon src="Media/Glyphs/Gear.svg" className={styles.maintBtnIcon} tinted={true} />
                                                <span>{t("Settings.ResetBtn", "Restore Defaults")}</span>
                                            </button>
                                        </div>

                                        <div className={styles.actionCard}>
                                            <div className={styles.actionCardLeft}>
                                                <div className={`${styles.actionBadge} ${styles.actionBadgeDelete}`}>
                                                    <Icon src="Media/Glyphs/Trash.svg" className={styles.actionBadgeIcon} tinted={true} />
                                                </div>
                                                <div className={styles.actionCardTexts}>
                                                    <span className={styles.actionCardTitle}>{t("Settings.DeleteAll.Title", "Delete All Tram Lines & Stops")}</span>
                                                    <span className={styles.actionCardDesc}>{t("Settings.DeleteAll.Desc", "Wipe all tram lines and trackside stops citywide, including manual lines. (Stations & depots preserved).")}</span>
                                                </div>
                                            </div>
                                            <button
                                                type="button"
                                                className={`${styles.maintBtn} ${styles.deleteBtn}`}
                                                onClick={() => setConfirmModal({
                                                    title: t("Settings.DeleteAll.Title", "Delete All Tram Lines & Stops"),
                                                    msg: t("Settings.DeleteAll.ConfirmMsg", "Warning: This action deletes ALL tram lines and trackside/curbside tram stops in your city, including manually created lines and stops. Stations and depots will be preserved. This action cannot be undone."),
                                                    action: () => trigger("autoTramLines", "deleteAllLinesAndStops")
                                                })}
                                            >
                                                <Icon src="Media/Glyphs/Trash.svg" className={styles.maintBtnIcon} tinted={true} />
                                                <span>{t("Settings.DeleteAll.Button", "Delete All")}</span>
                                            </button>
                                        </div>
                                    </div>

                                    {customizationStatus && <div className={styles.successBanner}>{customizationStatus}</div>}
                                </div>

                                <div className={styles.footerText}>
                                    {t("Settings.Footer", "Auto Tram Lines v{0} · Cities: Skylines II", modVersion)}
                                </div>
                            </div>
                        </Scrollable>
                    )}
                </div>

            </ErrorBoundary>
        </div>

        {confirmModal && (
            <Portal>
                <div style={{ position: "fixed", top: 0, left: 0, width: "100vw", height: "100vh", zIndex: 100000, pointerEvents: "auto" }}>
                    <ConfirmationDialog
                        title={confirmModal.title}
                        message={confirmModal.msg}
                        confirm={t("Dialog.Confirm", "Confirm")}
                        cancel={t("Dialog.Cancel", "Cancel")}
                        cancellable={true}
                        dismissible={true}
                        zIndex={100000}
                        onConfirm={() => {
                            const act = confirmModal.action;
                            setConfirmModal(null);
                            act();
                        }}
                        onCancel={() => {
                            setConfirmModal(null);
                        }}
                    />
                </div>
            </Portal>
        )}
        </>
    );
};
