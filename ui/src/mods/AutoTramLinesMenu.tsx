import React from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Button, Tooltip, Portal } from "cs2/ui";
import { PlanPanel } from "./PlanPanel";
import { useTranslation } from "./useTranslation";
import styles from "./AutoTramLinesMenu.module.scss";

const panelVisibleBinding = bindValue<boolean>("autoTramLines", "panelVisible", false);
const planStatusBinding = bindValue<string>("autoTramLines", "planStatus", "idle");
const planJsonBinding = bindValue<string>("autoTramLines", "planJson", "[]");

export const AutoTramLinesMenuButton: React.FC = () => {
    const t = useTranslation();
    const panelVisible = useValue(panelVisibleBinding);
    const planStatus = useValue(planStatusBinding);
    const planJson = useValue(planJsonBinding);

    let routeCount = 0;
    if (planStatus === "ready" && planJson) {
        try {
            const routes = JSON.parse(planJson);
            if (Array.isArray(routes)) {
                routeCount = routes.filter((r: any) => Boolean(r.Enabled ?? r.enabled)).length;
            }
        } catch {
            // Ignore JSON parse error
        }
    }

    const handleToggle = () => {
        trigger("autoTramLines", "togglePanel");
    };

    return (
        <div className={styles.container}>
            <Tooltip tooltip={t("Menu.Tooltip", "Auto Tram Lines — Plan Mode")}>
                <Button
                    variant="floating"
                    src="Media/Game/Icons/Tram.svg"
                    selected={panelVisible}
                    onSelect={handleToggle}
                    className={styles.toolbarButton}
                >
                    {routeCount > 0 && <span className={styles.badge}>{routeCount}</span>}
                </Button>
            </Tooltip>
        </div>
    );
};

export const AutoTramLinesPanel: React.FC = () => {
    const panelVisible = useValue(panelVisibleBinding);

    const handleClose = () => {
        trigger("autoTramLines", "closePanel");
    };

    if (!panelVisible) return null;

    return (
        <Portal>
            <PlanPanel onClose={handleClose} />
        </Portal>
    );
};

export const AutoTramLinesMenu = AutoTramLinesMenuButton;
