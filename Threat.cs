using System.Collections.Generic;
using Sandbox.Game.Entities;
using VRageMath;

namespace IncomingFireAssist
{
    internal enum ThreatLevel
    {
        /// <summary>Ne passe pas par le vaisseau.</summary>
        Safe = 0,

        /// <summary>Entre dans la boîte englobante (ou le souffle) mais ne touche aucun bloc.</summary>
        NearMiss = 1,

        /// <summary>Touchera un bloc (ou le personnage) si rien ne change.</summary>
        Hit = 2,

        /// <summary>Missile guidé qui se dirige vers le vaisseau.</summary>
        GuidedLock = 3,
    }

    /// <summary>Un tir ou un missile suivi, avec sa trajectoire prédite.</summary>
    internal sealed class Threat
    {
        public bool IsMissile;
        public bool Heavy;
        public bool Guided;

        /// <summary>Obus de railgun : dessiné en violet et toujours prioritaire.</summary>
        public bool Railgun;
        public string Name;

        /// <summary>Point de départ du tir.</summary>
        public Vector3D Origin;

        /// <summary>Trajectoire future dans le monde ; Path[0] est la position actuelle.</summary>
        public readonly List<Vector3D> Path = new List<Vector3D>(64);

        /// <summary>Instant (s, depuis maintenant) de chaque point de <see cref="Path"/>.</summary>
        public readonly List<double> Times = new List<double>(64);

        /// <summary>Trajectoire en ligne droite (pas de gravité) : un seul segment suffit pour la dessiner.</summary>
        public bool Straight;

        /// <summary>Marge supplémentaire autour du vaisseau (rayon d'explosion).</summary>
        public double ExtraMargin;

        public double Distance;
        public ThreatLevel Level;
        public double TimeToImpact;

        /// <summary>Point d'impact sur la coque, à la position actuelle du vaisseau.</summary>
        public Vector3D ImpactPoint;

        /// <summary>Grille dont une cellule sera touchée, null si aucune (personnage, frôlement, missile guidé).</summary>
        public MyCubeGrid HitGrid;

        /// <summary>Cellule de <see cref="HitGrid"/> (un cube de la grille, pas le bloc entier) qui sera touchée.</summary>
        public Vector3I HitCell;

        /// <summary>Direction du mouvement du tir par rapport au vaisseau, au moment de l'impact.</summary>
        public Vector3D IncomingDir;

        /// <summary>Direction dans laquelle déplacer le vaisseau pour esquiver.</summary>
        public Vector3D DodgeDir;

        /// <summary>Déplacement (m) nécessaire pour esquiver.</summary>
        public double DodgeDistance;

        /// <summary>Accélération (m/s²) nécessaire pour esquiver à temps.</summary>
        public double DodgeAccelRequired;

        /// <summary>Accélération disponible (m/s²) dans la direction d'esquive, NaN si inconnue.</summary>
        public double DodgeAccelAvailable;

        public void Reset()
        {
            IsMissile = Heavy = Guided = Railgun = Straight = false;
            Name = null;
            Origin = Vector3D.Zero;
            Path.Clear();
            Times.Clear();
            ExtraMargin = Distance = TimeToImpact = 0;
            Level = ThreatLevel.Safe;
            ImpactPoint = IncomingDir = DodgeDir = Vector3D.Zero;
            HitGrid = null;
            HitCell = Vector3I.Zero;
            DodgeDistance = DodgeAccelRequired = 0;
            DodgeAccelAvailable = double.NaN;
        }

        public bool IsDangerous => Level >= ThreatLevel.Hit;
    }
}
