using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.SceneFlow;

namespace AutoTramLines
{
    public class Mod : IMod
    {
        public static ILog log = LogManager.GetLogger($"{nameof(AutoTramLines)}.{nameof(Mod)}").SetShowsErrorsInUI(false);
        public static Setting setting { get; private set; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            log.Info(nameof(OnLoad));

            if (GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset))
                log.Info($"Current mod asset at {asset.path}");

            setting = new Setting(this);
            setting.RegisterInOptionsUI();
            ModLocalization.LoadAll(GameManager.instance.localizationManager, setting);
            AssetDatabase.global.LoadSettings(nameof(AutoTramLines), setting, new Setting(this));

            // Run scanners and generator in Modification1 before GenerateObjectsSystem so actions
            // execute cleanly even while the simulation is paused and before lane/composition rebuilds.
            updateSystem.UpdateBefore<TramDepotFinderSystem, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<TramNetworkScanner, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<TramNetworkAssigner, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);
            updateSystem.UpdateBefore<TramLineGenerator, Game.Tools.GenerateObjectsSystem>(SystemUpdatePhase.Modification1);

            updateSystem.UpdateBefore<AutoTramLinesPreCompositionSystem, Game.Net.CompositionSelectSystem>(SystemUpdatePhase.Modification3);
            updateSystem.UpdateAfter<AutoTramLinesTrafficSyncSystem, Game.Prefabs.NetCompositionSystem>(SystemUpdatePhase.Modification4);

            updateSystem.UpdateAt<AutoTramLinesUISystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<PlanTramOverlaySystem>(SystemUpdatePhase.Rendering);

            log.Info("AutoTramLines loaded and systems registered.");
        }

        public void OnDispose()
        {
            log.Info(nameof(OnDispose));
            if (setting != null)
            {
                setting.UnregisterInOptionsUI();
                setting = null;
            }
        }
    }
}
