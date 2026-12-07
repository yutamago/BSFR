using System.Runtime.CompilerServices;
using IPA;
using IPA.Config.Stores;
using UnityEngine;
using Logger = IPA.Logging.Logger;

[assembly: InternalsVisibleTo(GeneratedStore.AssemblyVisibilityTarget)]

namespace BSFR
{
    [Plugin(RuntimeOptions.SingleStartInit)]
    public class Plugin
    {
        private GameObject? _host;

        [Init]
        public Plugin(Logger logger, IPA.Config.Config config)
        {
            Log = logger;
            Config = config.Generated<PluginConfig>();
        }

        internal static Logger Log { get; private set; } = null!;

        internal static PluginConfig Config { get; private set; } = null!;

        [OnStart]
        public void OnStart()
        {
            // OpenXR Feature Manager adds the feature and restarts OpenXR before the first scene initializes.
            EyeGaze.Register();
            _host = new GameObject("BSFR");
            Object.DontDestroyOnLoad(_host);
            _host.AddComponent<DebugPanel>();
            _host.AddComponent<Foveation>();
        }

        [OnExit]
        public void OnExit()
        {
            if (_host != null)
            {
                Object.Destroy(_host);
            }
        }
    }
}
