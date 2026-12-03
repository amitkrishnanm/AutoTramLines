import { ModRegistrar } from "cs2/modding";
import { AutoTramLinesMenuButton, AutoTramLinesPanel } from "./mods/AutoTramLinesMenu";

const register: ModRegistrar = (moduleRegistry) => {
    moduleRegistry.append("UniversalModMenu", AutoTramLinesMenuButton);
    moduleRegistry.append("Game", AutoTramLinesPanel);
};

export default register;
