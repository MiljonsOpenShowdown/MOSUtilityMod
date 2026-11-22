using IPA;
using IPA.Config;
using IPA.Config.Stores;
using MOSUtilityMod.Configuration;
using MOSUtilityMod.Installers;
using SiraUtil.Zenject;
using IPALogger = IPA.Logging.Logger;

namespace MOSUtilityMod
{
    [Plugin(RuntimeOptions.SingleStartInit), NoEnableDisable]
    internal class Plugin
    {
        /// <summary>BSIPA's logger: only for SiraUtil and as <see cref="ModLog"/>'s fallback. Log through <see cref="ModLog"/>.</summary>
        internal static IPALogger Log { get; private set; }

        [Init]
        // Pin the file to UserData/MOSUtilityMod.json; BSIPA would otherwise use the display name ("MOS Utility Mod").
        public Plugin(IPALogger logger, [Config.Name("MOSUtilityMod")] Config config, Zenjector zenjector)
        {
            Log = logger;
            var pluginConfig = config.Generated<PluginConfig>();

            zenjector.UseLogger(logger);
            zenjector.Install<MenuInstaller>(Location.Menu, pluginConfig);
            ModLog.Info("MOSUtilityMod initialized.");
        }

        // BSIPA calls this on the main thread when the game exits; [NoEnableDisable] only silences the missing-method notices.
        [OnExit]
        public void OnExit() => ModLog.Close();
    }
}
