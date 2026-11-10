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
        internal static IPALogger Log { get; private set; }

        [Init]
        // Pin the file to UserData/MOSUtilityMod.json; BSIPA would otherwise use the display name ("MOS Utility Mod").
        public Plugin(IPALogger logger, [Config.Name("MOSUtilityMod")] Config config, Zenjector zenjector)
        {
            Log = logger;
            var pluginConfig = config.Generated<PluginConfig>();

            zenjector.UseLogger(logger);
            zenjector.Install<MenuInstaller>(Location.Menu, pluginConfig);
            Log.Info("MOSUtilityMod initialized.");
        }
    }
}
