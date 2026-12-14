using VRage.Plugins;

namespace IncomingFireAssist
{
    /// <summary>
    /// Point d'entrée exigé par Pulsar. Tout le travail est fait dans <see cref="IncomingFireSession"/>,
    /// un composant de session que Pulsar enregistre automatiquement à chaque chargement de partie.
    /// </summary>
    public class Plugin : IPlugin
    {
        public void Init(object gameInstance)
        {
        }

        public void Update()
        {
        }

        public void Dispose()
        {
        }
    }
}
