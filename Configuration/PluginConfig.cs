using System.Collections.Generic;
using System.Runtime.CompilerServices;
using IPA.Config.Stores;
using IPA.Config.Stores.Attributes;
using IPA.Config.Stores.Converters;

[assembly: InternalsVisibleTo(GeneratedStore.AssemblyVisibilityTarget)]

namespace MOSUtilityMod.Configuration
{
    // Backed by UserData/MOSUtilityMod.json. No in-game settings UI by design.
    internal class PluginConfig
    {
        // Tried in order on connect failure, cycling within the reconnect backoff.
        [UseConverter(typeof(ListConverter<string>))]
        public virtual List<string> ServerBaseUrls { get; set; } = new List<string>
        {
            "wss://mostourneys.com",
            "wss://mos.hawk.quest",
            "ws://localhost:3000",
        };

        // Placement. By default the panel takes the spot of the game's right menu screen (where TA shows Patch Notes);
        // that screen is empty inside a TA match room. The old PanelPos*/PanelRotY keys are no longer read and are dropped
        // from the file the next time BSIPA saves it.
        public virtual bool AnchorToRightScreen { get; set; } = true;

        // Offsets in metres along the panel's own right / up / forward axes, applied after anchoring (or to the fallback spot).
        public virtual float OffsetX { get; set; } = 0f;

        public virtual float OffsetY { get; set; } = 0f;

        public virtual float OffsetZ { get; set; } = 0f;

        // Size multiplier on top of the right screen's own scale.
        public virtual float Scale { get; set; } = 1f;
    }
}
