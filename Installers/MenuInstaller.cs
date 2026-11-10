using MOSUtilityMod.Configuration;
using MOSUtilityMod.TA;
using MOSUtilityMod.UI;
using Zenject;

namespace MOSUtilityMod.Installers
{
    internal class MenuInstaller : Installer
    {
        private readonly PluginConfig _config;

        public MenuInstaller(PluginConfig config) => _config = config;

        public override void InstallBindings()
        {
            Container.BindInstance(_config).AsSingle();
            Container.Bind<TournamentAssistantAdapter>().AsSingle();
            Container.Bind<MatchPanelView>().FromNewComponentAsViewController().AsSingle();
            Container.BindInterfacesTo<MatchPanelController>().AsSingle();
        }
    }
}
