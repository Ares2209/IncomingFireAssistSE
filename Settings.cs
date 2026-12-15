namespace IncomingFireAssist
{
    /// <summary>
    /// Réglages du plugin. Modifie les valeurs ici puis relance le jeu (Pulsar recompile le dossier).
    /// </summary>
    public static class Settings
    {
        /// <summary>Activé au démarrage. Ctrl + Maj + T bascule en jeu.</summary>
        public static bool Enabled = true;

        /// <summary>Distance (m) au-delà de laquelle tirs et missiles sont ignorés.</summary>
        public static double ScanRange = 4000;

        /// <summary>Durée maximale (s) de la prédiction.</summary>
        public static double Horizon = 20;

        /// <summary>Marge (m) ajoutée autour de la boîte englobante du vaisseau.</summary>
        public static double HitMargin = 2;

        /// <summary>
        /// Dégâts (masse + explosion) à partir desquels un projectile est « lourd » : artillerie, canon d'assaut, railgun.
        /// Les projectiles lourds ont toujours leur trajectoire dessinée ; les légers (gatling, fusil) seulement s'ils vont toucher.
        /// </summary>
        public static float HeavyDamageThreshold = 100f;

        /// <summary>Dessine aussi, en rouge pâle, les trajectoires des tirs lourds qui ne vont pas toucher.</summary>
        public static bool DrawSafeHeavyTrajectories = true;

        /// <summary>Nombre maximum de trajectoires dessinées (les plus dangereuses puis les plus proches d'abord).</summary>
        public static int MaxDrawnTrajectories = 40;

        /// <summary>Nombre maximum de lignes d'alerte sur le HUD.</summary>
        public static int MaxHudLines = 4;

        /// <summary>
        /// En multijoueur le client ne connaît pas la cible d'un missile guidé : il est considéré comme
        /// « sur toi » s'il s'approche avec un angle inférieur à ce cône (degrés).
        /// </summary>
        public static double GuidedConeDegrees = 30;

        /// <summary>
        /// Munitions affichées seulement quand on n'est pas assis : gatlings (chargeur NATO_25x184mm → LargeCaliber)
        /// et tourelles intérieures (AntiPersonnelTurret_Mag → AntiPersonnelTurretMunition).
        /// Assis dans un siège (cockpit, siège passager, poste de contrôle), seules les autres armes sont affichées.
        /// </summary>
        public static string[] StandingAmmoSubtypes = { "LargeCaliber", "AntiPersonnelTurretMunition" };

        /// <summary>Un obus dont le sous-type contient ce texte est un tir de railgun (violet, priorité max).</summary>
        public static string RailgunAmmoKeyword = "Railgun";

        /// <summary>Joue un son quand une nouvelle menace lourde apparaît.</summary>
        public static bool AlertSound = true;
    }
}
