import React, { useState, useMemo, useRef, useEffect } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Panel, Icon, Scrollable, Tooltip, Portal } from "cs2/ui";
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
const modVersionBinding = bindValue<string>("autoTramLines", "modVersion", "1.0.0");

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
    const [showStopModelModal, setShowStopModelModal] = useState(false);
    const [showFleetModal, setShowFleetModal] = useState(false);
    const [confirmModal, setConfirmModal] = useState<{ title: string; msg: string; action: () => void } | null>(null);

    // Draggable window coordinates
    const [pos, setPos] = useState<{ x: number; y: number }>(() => ({
        x: Math.max(40, window.innerWidth - 650),
        y: 85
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

    const lineTypeLabel = (lineType: string) => {
        if (lineType === "Pendulum") return t("Route.Type.Pendulum", "Shuttle");
        if (lineType === "HubShuttle") return t("Route.Type.HubShuttle", "Hub Express");
        return t("Route.Type.Loop", "Loop");
    };

    return (
        <Panel
            className={styles.panel}
            style={{ left: `${pos.x}px`, top: `${pos.y}px` }}
            header={
                <div
                    className={styles.header}
                    onMouseDown={(e) => {
                        if (e.button !== 0) return;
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
                        {planStatus === "ready" && (
                            <span className={styles.badge}>{t("Header.Variant", "Variant #{0}", planSeed)}</span>
                        )}
                    </div>
                    <button type="button" className={styles.closeBtn} onClick={onClose}>
                        <Icon src="Media/Glyphs/Close.svg" className={styles.closeIcon} tinted={true} />
                    </button>
                </div>
            }
        >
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
                            <div className={styles.rowBetween}>
                                <div>
                                    <div className={styles.settingLabel}>{t("District.Label", "District Area Scope")}</div>
                                    <div className={styles.hint}>{t("District.Hint.Plan", "Choose a specific district to plan tram lines for, or plan citywide")}</div>
                                </div>
                                <DistrictDropdown
                                    districts={districts}
                                    selectedId={selectedDistrict}
                                    onSelect={(id) => trigger("autoTramLines", "setSelectedDistrict", id)}
                                    t={t}
                                />
                            </div>

                            <div className={styles.actionsRow}>
                                <Tooltip tooltip={t("Plan.Calculate", "Calculate Tram Plan")}>
                                    <button
                                        type="button"
                                        className={styles.primaryBtn}
                                        disabled={isBusy}
                                        onClick={() => trigger("autoTramLines", "calculatePlan")}
                                    >
                                        {planStatus === "planning"
                                            ? t("Action.Planning", "Planning...")
                                            : t("Plan.Calculate", "Calculate Tram Plan")}
                                    </button>
                                </Tooltip>

                                {routes.length > 0 && (
                                    <>
                                        <Tooltip tooltip={t("Action.NewPlan.Tooltip", "Calculate an alternative layout with different loop and shuttle pairings")}>
                                            <button
                                                type="button"
                                                className={styles.secondaryBtn}
                                                disabled={isBusy}
                                                onClick={() => trigger("autoTramLines", "newAlternativePlan")}
                                            >
                                                {t("Action.NewPlan", "New Plan")}
                                            </button>
                                        </Tooltip>
                                        <Tooltip tooltip={t("Action.Build.Tooltip", "Construct only the enabled tram lines and checked stops")}>
                                            <button
                                                type="button"
                                                className={styles.successBtn}
                                                disabled={isBusy || stats.lines === 0}
                                                onClick={() => trigger("autoTramLines", "buildPlan")}
                                            >
                                                {planStatus === "building"
                                                    ? t("Action.Building", "Building...")
                                                    : t("Action.BuildSelected", "Build Selected ({0})", stats.lines)}
                                            </button>
                                        </Tooltip>
                                        <Tooltip tooltip={t("Action.Discard.Tooltip", "Discard current plan without placing any stops or lines")}>
                                            <button
                                                type="button"
                                                className={styles.secondaryBtn}
                                                disabled={isBusy}
                                                onClick={() => trigger("autoTramLines", "discardPlan")}
                                            >
                                                {t("Action.Discard", "Discard")}
                                            </button>
                                        </Tooltip>
                                    </>
                                )}
                            </div>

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

                            <Scrollable vertical trackVisibility="scrollable" className={styles.scrollArea}>
                                <div className={styles.scrollInner}>
                                    {diagnostics && (
                                        <div className={styles.healthCard}>
                                            <div className={styles.healthHeader} onClick={() => setDiagExpanded(!diagExpanded)}>
                                                <span className={styles.healthMeta}>
                                                    {t("Diagnostics.Header", "Track Network Health ({0} islands · {1} depots)", diagnostics.IslandCount, diagnostics.TramDepotCount)}
                                                </span>
                                                <div className={styles.rowStart}>
                                                    {diagnostics.DeadEndStubCount === 0 && diagnostics.DisconnectedIslandCount === 0 && diagnostics.CanPlan && (
                                                        <span className={styles.diagPillGood}>OK</span>
                                                    )}
                                                    {diagnostics.DisconnectedIslandCount > 0 && (
                                                        <span className={styles.diagPillErr}>{diagnostics.DisconnectedIslandCount} {t("Diagnostics.IslandBadge", "Disconnected Island")}</span>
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
                                                                        ? t("Diagnostics.IslandBadge", "Disconnected Island")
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
                                            <div className={styles.statsGrid}>
                                                <div className={styles.statBox}>
                                                    <span className={styles.statValue}>{stats.lines}</span>
                                                    <span className={styles.statLabel}>{t("Stats.SelectedLines", "Selected Lines")}</span>
                                                </div>
                                                <div className={styles.statBox}>
                                                    <span className={styles.statValue}>{stats.stops}</span>
                                                    <span className={styles.statLabel}>{t("Stats.ActiveStops", "Active Stops")}</span>
                                                </div>
                                                <div className={styles.statBox}>
                                                    <span className={styles.statValue}>{t("Stats.DistanceKm", "{0} km", stats.km)}</span>
                                                    <span className={styles.statLabel}>{t("Stats.Coverage", "Track Length")}</span>
                                                </div>
                                            </div>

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
                                            <div className={styles.card}>
                                                <div className={styles.rowBetween}>
                                                    <div style={{ flex: 1 }}>
                                                        <div className={styles.settingLabel}>{t("Plan.StopsOnly.Title", "Need Tram Stops Only?")}</div>
                                                        <div className={styles.hint}>{t("Plan.StopsOnly.Desc", "Switch to the Stops tab to place tram stops without automated routes.")}</div>
                                                    </div>
                                                    <button type="button" className={styles.secondaryBtn} onClick={() => setActiveTab("stops")}>
                                                        {t("Plan.StopsOnly.Button", "Stops Tab")}
                                                    </button>
                                                </div>
                                            </div>
                                        </>
                                    )}
                                </div>
                            </Scrollable>
                        </>
                    )}

                    {activeTab === "stops" && (
                        <Scrollable vertical trackVisibility="scrollable" className={styles.scrollArea}>
                            <div className={styles.scrollInner}>
                                <div className={styles.statusBanner}>
                                    {t("Stops.Banner", "Generate tram stops along existing tram tracks and tram-enabled roads without drawing routes. Place stops across your district and assign lines manually whenever you are ready.")}
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.rowBetween}>
                                        <div>
                                            <div className={styles.settingLabel}>{t("Stops.TargetDistrict", "Target District / Area")}</div>
                                            <div className={styles.hint}>{t("District.Hint.Stops", "Scope tram stop placement and cleanup to a specific district or citywide")}</div>
                                        </div>
                                        <DistrictDropdown
                                            districts={districts}
                                            selectedId={selectedDistrict}
                                            onSelect={(id) => trigger("autoTramLines", "setSelectedDistrict", id)}
                                            t={t}
                                        />
                                    </div>
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Stops.DensityGroup", "Stop Density & Spacing")}</div>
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

                                    <div className={styles.sliderRow}>
                                        <div className={styles.rowBetween}>
                                            <span className={styles.settingLabel}>{t("Spacing.Title", "Target Stop Spacing")}</span>
                                            <span className={styles.badge}>{targetStopSpacing} m</span>
                                        </div>
                                        <input
                                            type="range"
                                            min={60}
                                            max={1000}
                                            step={10}
                                            value={targetStopSpacing}
                                            className={styles.sliderInput}
                                            onChange={(e) => trigger("autoTramLines", "setTargetStopSpacing", Number(e.target.value))}
                                        />
                                        <div className={styles.hint}>{t("Stops.Spacing.Desc", "Spacing interval between tram stops along track corridors.")}</div>
                                    </div>

                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.PreferMedian", "Prefer Median Platforms")}</span>
                                            <span className={styles.hint}>{t("Settings.PreferMedian.Desc", "Prefer center median platforms on divided streets when wide enough; otherwise use outer sidewalks.")}</span>
                                        </div>
                                        <Checkbox
                                            isChecked={preferMedian}
                                            onValueToggle={(v) => trigger("autoTramLines", "setPreferMedianStops", v)}
                                        />
                                    </div>

                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("DeadEnd.Title", "Trim & Skip Double-Track Dead Ends")}</span>
                                            <span className={styles.hint}>{t("Stops.DeadEnd.Desc", "Report double-track dead-end stubs needing loops and exclude them from stop placement.")}</span>
                                        </div>
                                        <Checkbox
                                            isChecked={skipDeadEnds}
                                            onValueToggle={(v) => trigger("autoTramLines", "setSkipDeadEnds", v)}
                                        />
                                    </div>
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Stops.Actions", "Stops Generator Actions")}</div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Stops.Place.Title", "Place Tram Stops in Area")}</span>
                                            <span className={styles.hint}>{t("Stops.Place.Desc", "Place median or curbside tram stops along existing tram tracks in {0} without creating lines.", selectedDistrictName)}</span>
                                        </div>
                                        <button
                                            type="button"
                                            className={styles.primaryBtn}
                                            onClick={() => trigger("autoTramLines", "placeStopsOnly")}
                                        >
                                            {t("Stops.Place.Button", "Place Stops")}
                                        </button>
                                    </div>

                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Stops.Clear.Title", "Clear Unused Tram Stops")}</span>
                                            <span className={styles.hint}>{t("Stops.Clear.Desc", "Remove orphaned trackside tram stops in {0} that have no active tram lines.", selectedDistrictName)}</span>
                                        </div>
                                        <button
                                            type="button"
                                            className={styles.secondaryBtn}
                                            onClick={() => setConfirmModal({
                                                title: t("Stops.Clear.ConfirmTitle", "Clear Unused Tram Stops"),
                                                msg: t("Stops.Clear.ConfirmMsg", "Remove all roadside and trackside tram stops in \"{0}\" that are not currently assigned to any tram line? Tram stations and depots will be preserved.", selectedDistrictName),
                                                action: () => trigger("autoTramLines", "clearUnusedStops")
                                            })}
                                        >
                                            {t("Stops.Clear.Button", "Clear Unused")}
                                        </button>
                                    </div>
                                </div>

                                {statusMessage && <div className={styles.statusBanner}>{statusMessage}</div>}
                            </div>
                        </Scrollable>
                    )}

                    {activeTab === "settings" && (
                        <Scrollable vertical trackVisibility="scrollable" className={styles.scrollArea}>
                            <div className={styles.scrollInner}>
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
                                    <div className={styles.cardTitle}>{t("Fleet.GroupTitle", "Tram Vehicle & Ticket Price")}</div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Fleet.SummaryTitle", "Tram Vehicle & Ticket Price")}</span>
                                            <span className={styles.hint}>
                                                {t("Fleet.SummaryDesc", "Tram: {0} · Ticket: {1}", fleetSummaryLabel, ticketPrice === 0 ? t("Fleet.Price.Free", "Free ($0)") : `$${ticketPrice}`)}
                                            </span>
                                        </div>
                                        <button type="button" className={styles.secondaryBtn} onClick={() => setShowFleetModal(true)}>
                                            {t("Fleet.ConfigureBtn", "Configure")}
                                        </button>
                                    </div>
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Prefab.Models", "Tram Stop Models")}</div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{stopModelSummary}</span>
                                            <span className={styles.hint}>{t("Prefab.Desc", "Select which tram stop models to spawn. Multiple selections will be mixed along routes.")}</span>
                                        </div>
                                        <button type="button" className={styles.secondaryBtn} onClick={() => setShowStopModelModal(true)}>
                                            {t("Fleet.ConfigureBtn", "Configure")}
                                        </button>
                                    </div>
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Settings.TramBehavior", "Track & Platform Rules")}</div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.PreferMedian", "Prefer Median Platforms")}</span>
                                            <span className={styles.hint}>{t("Settings.PreferMedian.Desc", "Prefer center median platforms on divided streets when wide enough; otherwise use outer sidewalks.")}</span>
                                        </div>
                                        <Checkbox isChecked={preferMedian} onValueToggle={(v) => trigger("autoTramLines", "setPreferMedianStops", v)} />
                                    </div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.AllowTwoway", "Allow Single-Track Termini")}</span>
                                            <span className={styles.hint}>{t("Settings.AllowTwoway.Desc", "Enable out-and-back pendulum shuttle lines that reverse at two-way single-track termini.")}</span>
                                        </div>
                                        <Checkbox isChecked={allowTwoway} onValueToggle={(v) => trigger("autoTramLines", "setAllowTwowayTermini", v)} />
                                    </div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("DeadEnd.Title", "Trim & Skip Double-Track Dead Ends")}</span>
                                            <span className={styles.hint}>{t("Settings.DeadEnd.Desc", "Trim unreachable double-track dead-end stubs that cannot reverse without a loop.")}</span>
                                        </div>
                                        <Checkbox isChecked={skipDeadEnds} onValueToggle={(v) => trigger("autoTramLines", "setSkipDeadEnds", v)} />
                                    </div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.HighlightDiag", "Highlight Track Diagnostics in 3D")}</span>
                                            <span className={styles.hint}>{t("Settings.HighlightDiag.Desc", "Draw warning rings on disconnected tram track islands and dead-end stubs without loops.")}</span>
                                        </div>
                                        <Checkbox isChecked={highlightDiag} onValueToggle={(v) => trigger("autoTramLines", "setHighlightDiagnostics", v)} />
                                    </div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.ConnectHubs", "Connect Transit Hubs")}</span>
                                            <span className={styles.hint}>{t("Settings.ConnectHubs.Desc", "Generate dedicated tram express lines linking major tram stations and intermodal hubs.")}</span>
                                        </div>
                                        <Checkbox isChecked={connectHubs} onValueToggle={(v) => trigger("autoTramLines", "setConnectTransitHubs", v)} />
                                    </div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.AutoGenerate", "Auto-Generate on City Load")}</span>
                                            <span className={styles.hint}>{t("Settings.AutoGenerate.Desc", "Automatically calculate a tram plan preview after loading a city.")}</span>
                                        </div>
                                        <Checkbox isChecked={autoGenLoad} onValueToggle={(v) => trigger("autoTramLines", "setAutoGenerateOnLoad", v)} />
                                    </div>
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Settings.Sizing", "Route & Line Sizing")}</div>
                                    <div className={styles.sliderRow}>
                                        <div className={styles.rowBetween}>
                                            <span className={styles.settingLabel}>{t("Settings.MinStops", "Minimum Stops Per Line")}</span>
                                            <span className={styles.badge}>{minStops}</span>
                                        </div>
                                        <input type="range" min={2} max={30} step={1} value={minStops} className={styles.sliderInput}
                                            onChange={(e) => trigger("autoTramLines", "setMinStopsPerLine", Number(e.target.value))} />
                                        <div className={styles.hint}>{t("Settings.MinStops.Desc", "Minimum stops required to form a valid tram route (2–30).")}</div>
                                    </div>

                                    <div className={styles.sliderRow}>
                                        <div className={styles.rowBetween}>
                                            <span className={styles.settingLabel}>{t("Settings.MaxStops", "Maximum Stops Per Line")}</span>
                                            <span className={styles.badge}>{maxStops}</span>
                                        </div>
                                        <input type="range" min={4} max={50} step={1} value={maxStops} className={styles.sliderInput}
                                            onChange={(e) => trigger("autoTramLines", "setMaxStopsPerLine", Number(e.target.value))} />
                                        <div className={styles.hint}>{t("Settings.MaxStops.Desc", "Maximum stops on a single tram route before closing loop or returning (4–50).")}</div>
                                    </div>

                                    <div className={styles.sliderRow}>
                                        <div className={styles.rowBetween}>
                                            <span className={styles.settingLabel}>{t("Settings.MaxLength", "Maximum Route Length")}</span>
                                            <span className={styles.badge}>{(maxLength / 1000).toFixed(1)} km</span>
                                        </div>
                                        <input type="range" min={1000} max={40000} step={500} value={maxLength} className={styles.sliderInput}
                                            onChange={(e) => trigger("autoTramLines", "setMaxRouteLength", Number(e.target.value))} />
                                        <div className={styles.hint}>{t("Settings.MaxLength.Desc", "Maximum total route length. Longer corridors are split into multiple lines.")}</div>
                                    </div>
                                </div>

                                <div className={styles.card}>
                                    <div className={styles.cardTitle}>{t("Settings.Maintenance", "Network Maintenance & Tools")}</div>
                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.Repair.Title", "Repair Broken Tram Lines")}</span>
                                            <span className={styles.hint}>{t("Settings.Repair.Desc", "Re-evaluate pathfinding failures and nudge conflicted trackside stops.")}</span>
                                        </div>
                                        <button
                                            type="button"
                                            className={styles.secondaryBtn}
                                            onClick={() => setConfirmModal({
                                                title: t("Settings.Repair.Title", "Repair Broken Tram Lines"),
                                                msg: t("Settings.Repair.ConfirmMsg", "This will scan all tram lines, adjust problematic stop positions that failed pathfinding, and re-calculate route paths. Continue?"),
                                                action: () => trigger("autoTramLines", "repairBrokenLines")
                                            })}
                                        >
                                            {t("Settings.Repair.Button", "Repair")}
                                        </button>
                                    </div>

                                    <div className={styles.settingRow}>
                                        <div className={styles.settingTextCol}>
                                            <span className={styles.settingLabel}>{t("Settings.DeleteAll.Title", "Delete All Tram Lines & Stops")}</span>
                                            <span className={styles.hint}>{t("Settings.DeleteAll.Desc", "Wipe all tram lines and trackside stops citywide, including manual lines. (Stations & depots preserved).")}</span>
                                        </div>
                                        <button
                                            type="button"
                                            className={styles.dangerBtn}
                                            onClick={() => setConfirmModal({
                                                title: t("Settings.DeleteAll.Title", "Delete All Tram Lines & Stops"),
                                                msg: t("Settings.DeleteAll.ConfirmMsg", "Warning: This action deletes ALL tram lines and trackside/curbside tram stops in your city, including manually created lines and stops. Stations and depots will be preserved. This action cannot be undone."),
                                                action: () => trigger("autoTramLines", "deleteAllLinesAndStops")
                                            })}
                                        >
                                            {t("Settings.DeleteAll.Button", "Delete All")}
                                        </button>
                                    </div>
                                </div>

                                <div className={styles.footerText}>
                                    {t("Settings.Footer", "Auto Tram Lines v{0} · Cities: Skylines II", modVersion)}
                                </div>
                            </div>
                        </Scrollable>
                    )}
                </div>

                {showStopModelModal && (
                    <Portal>
                        <div className={styles.modalBackdrop} onClick={() => setShowStopModelModal(false)}>
                            <div className={styles.modalBox} onClick={(e) => e.stopPropagation()}>
                                <div className={styles.rowBetween}>
                                    <span className={styles.modalTitle}>{t("Prefab.Models", "Tram Stop Models")}</span>
                                    <button type="button" className={styles.secondaryBtn} onClick={() => trigger("autoTramLines", "setSelectedStopPrefab", "All")}>
                                        {t("Prefab.SelectAll", "Select All")}
                                    </button>
                                </div>
                                <Scrollable vertical trackVisibility="scrollable" className={styles.modalScroll}>
                                    <div className={styles.modelGrid}>
                                        {stopModels.map(m => {
                                            const active = selectedStopSet.has(m.PrefabName);
                                            return (
                                                <div
                                                    key={m.PrefabName}
                                                    className={`${styles.modelCard} ${active ? styles.modelCardActive : ""}`}
                                                    onClick={() => toggleStopModelOption(m.PrefabName)}
                                                >
                                                    <Checkbox isChecked={active} onValueToggle={() => toggleStopModelOption(m.PrefabName)} />
                                                    <img src={m.Thumbnail} className={styles.modelThumb} alt="" />
                                                    <div style={{ flex: 1 }}>
                                                        <div className={styles.settingLabel}>{m.Title}</div>
                                                        <div className={styles.hint}>{m.Subtitle}</div>
                                                    </div>
                                                </div>
                                            );
                                        })}
                                    </div>
                                </Scrollable>
                                <div className={styles.rowBetween}>
                                    <span />
                                    <button type="button" className={styles.primaryBtn} onClick={() => setShowStopModelModal(false)}>
                                        {t("Dialog.Confirm", "Confirm")}
                                    </button>
                                </div>
                            </div>
                        </div>
                    </Portal>
                )}

                {showFleetModal && (
                    <Portal>
                        <div className={styles.modalBackdrop} onClick={() => setShowFleetModal(false)}>
                            <div className={styles.modalBox} onClick={(e) => e.stopPropagation()}>
                                <div className={styles.rowBetween}>
                                    <span className={styles.modalTitle}>{t("Fleet.GroupTitle", "Tram Vehicle & Ticket Price")}</span>
                                    <button type="button" className={styles.secondaryBtn} onClick={() => trigger("autoTramLines", "setSelectedTramVehicles", "Default")}>
                                        {t("Fleet.TramType.ResetAuto", "Auto")}
                                    </button>
                                </div>

                                <div className={styles.sliderRow}>
                                    <div className={styles.rowBetween}>
                                        <span className={styles.settingLabel}>{t("Fleet.Price.Title", "Ticket Price")}</span>
                                        <span className={styles.badge}>{ticketPrice === 0 ? t("Fleet.Price.Free", "Free ($0)") : `$${ticketPrice}`}</span>
                                    </div>
                                    <input
                                        type="range"
                                        min={ticketPriceMin}
                                        max={ticketPriceMax}
                                        step={1}
                                        value={ticketPrice}
                                        className={styles.sliderInput}
                                        onChange={(e) => trigger("autoTramLines", "setTicketPrice", Number(e.target.value))}
                                    />
                                </div>

                                <Scrollable vertical trackVisibility="scrollable" className={styles.modalScroll}>
                                    <div className={styles.modelGrid}>
                                        {tramVehicles.map(v => {
                                            const active = selectedVehicleNames.includes(v.PrefabName);
                                            const energyText = v.EnergyType === "Fuel"
                                                ? t("Fleet.TramType.Fuel", "Fuel")
                                                : t("Fleet.TramType.Electric", "Electric");
                                            return (
                                                <div
                                                    key={v.PrefabName}
                                                    className={`${styles.modelCard} ${active ? styles.modelCardActive : ""}`}
                                                    onClick={() => toggleTramVehicleOption(v.PrefabName)}
                                                >
                                                    <Checkbox isChecked={active} onValueToggle={() => toggleTramVehicleOption(v.PrefabName)} />
                                                    <img src={v.Thumbnail} className={styles.modelThumb} alt="" />
                                                    <div style={{ flex: 1 }}>
                                                        <div className={styles.settingLabel}>{v.Title}</div>
                                                        <div className={styles.hint}>{t("Fleet.TramType.CapacityEnergy", "{0} pax · {1}", v.Capacity, energyText)}</div>
                                                    </div>
                                                </div>
                                            );
                                        })}
                                    </div>
                                </Scrollable>

                                <div className={styles.card}>
                                    <div className={styles.settingRow}>
                                        <span className={styles.hint}>{t("Fleet.ApplyTram.Desc", "Update active tram lines in {0} to {1}.", selectedDistrictName, fleetSummaryLabel)}</span>
                                        <button type="button" className={styles.secondaryBtn} onClick={() => trigger("autoTramLines", "applyTramTypeToExisting")}>
                                            {t("Fleet.Apply.Button", "Apply")}
                                        </button>
                                    </div>
                                    <div className={styles.settingRow}>
                                        <span className={styles.hint}>{t("Fleet.ApplyPrice.Desc", "Set fare to {0} on active tram lines in {1}.", `$${ticketPrice}`, selectedDistrictName)}</span>
                                        <button type="button" className={styles.secondaryBtn} onClick={() => trigger("autoTramLines", "applyTicketPriceToExisting")}>
                                            {t("Fleet.Apply.Button", "Apply")}
                                        </button>
                                    </div>
                                </div>

                                <div className={styles.rowBetween}>
                                    <span />
                                    <button type="button" className={styles.primaryBtn} onClick={() => setShowFleetModal(false)}>
                                        {t("Dialog.Confirm", "Confirm")}
                                    </button>
                                </div>
                            </div>
                        </div>
                    </Portal>
                )}

                {confirmModal && (
                    <Portal>
                        <div className={styles.modalBackdrop} onClick={() => setConfirmModal(null)}>
                            <div className={styles.modalBox} onClick={(e) => e.stopPropagation()}>
                                <div className={styles.modalTitle}>{confirmModal.title}</div>
                                <div className={styles.hint}>{confirmModal.msg}</div>
                                <div className={styles.rowBetween}>
                                    <button type="button" className={styles.secondaryBtn} onClick={() => setConfirmModal(null)}>
                                        {t("Dialog.Cancel", "Cancel")}
                                    </button>
                                    <button
                                        type="button"
                                        className={styles.dangerBtn}
                                        onClick={() => {
                                            confirmModal.action();
                                            setConfirmModal(null);
                                        }}
                                    >
                                        {t("Dialog.Confirm", "Confirm")}
                                    </button>
                                </div>
                            </div>
                        </div>
                    </Portal>
                )}
            </ErrorBoundary>
        </Panel>
    );
};
