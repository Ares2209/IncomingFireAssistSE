using System;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using VRageMath;

namespace IncomingFireAssist
{
    /// <summary>Prédiction des trajectoires et détection des impacts.</summary>
    internal static class Predictor
    {
        private const double SampleStep = 0.1;
        private const int MaxSamples = 200;
        private const double MissileStep = 1.0 / 15.0;

        /// <summary>
        /// Temps (s) avant que le projectile atteigne sa portée maximale, borné à <paramref name="horizon"/>.
        /// Le jeu détruit un projectile quand |position − origine| ≥ portée max.
        /// </summary>
        public static double TimeToRangeLimit(Vector3D pos, Vector3D vel, Vector3D gravity, Vector3D origin, double maxRange, double horizon)
        {
            Vector3D fromOrigin = pos - origin;
            double range2 = maxRange * maxRange;
            if (fromOrigin.LengthSquared() >= range2)
                return 0;

            if (gravity.LengthSquared() < 1e-6)
            {
                // Ligne droite : on résout |D + V·t|² = R².
                double a = vel.LengthSquared();
                if (a < 1e-9)
                    return horizon;
                double b = 2 * fromOrigin.Dot(vel);
                double c = fromOrigin.LengthSquared() - range2;
                double t = (-b + Math.Sqrt(Math.Max(0, b * b - 4 * a * c))) / (2 * a);
                return Math.Min(t, horizon);
            }

            for (double t = SampleStep; t < horizon; t += SampleStep)
            {
                if ((fromOrigin + vel * t + gravity * (0.5 * t * t)).LengthSquared() >= range2)
                    return t;
            }
            return horizon;
        }

        /// <summary>
        /// Filtre rapide : la trajectoire peut-elle passer près du vaisseau ? Mouvement relatif en ligne droite,
        /// plus une marge qui couvre la courbure due à la gravité et à l'accélération du vaisseau.
        /// </summary>
        public static bool MayReach(Vector3D pos, Vector3D relVel, Vector3D relAccel, double duration, BoundingSphereD sphere, double extraMargin)
        {
            Vector3D r0 = pos - sphere.Center;
            double v2 = relVel.LengthSquared();
            double tc = v2 > 1e-9 ? MathHelper.Clamp(-r0.Dot(relVel) / v2, 0, duration) : 0;
            double closest = (r0 + relVel * tc).Length();
            double curvature = 0.5 * relAccel.Length() * duration * duration;
            return closest <= sphere.Radius + Settings.HitMargin + extraMargin + curvature;
        }

        /// <summary>
        /// Trajectoire exacte d'un projectile (balle, obus) : p(t) = P + V·t + ½·g·t², comme dans MyProjectile.Update.
        /// </summary>
        public static void BallisticPath(Threat threat, Vector3D pos, Vector3D vel, Vector3D gravity, double duration, bool fineSampling)
        {
            threat.Straight = gravity.LengthSquared() < 1e-6;
            int segments = threat.Straight && !fineSampling
                ? 1
                : MathHelper.Clamp((int)Math.Ceiling(duration / SampleStep), 1, MaxSamples);

            for (int i = 0; i <= segments; i++)
            {
                double t = duration * i / segments;
                threat.Path.Add(pos + vel * t + gravity * (0.5 * t * t));
                threat.Times.Add(t);
            }
        }

        /// <summary>
        /// Trajectoire d'un missile non guidé, en reproduisant MyMissile.UpdateBeforeSimulation :
        /// accélération dans l'axe jusqu'à la vitesse max, gravité si l'arme l'active, nez aligné sur la vitesse.
        /// </summary>
        public static void MissilePath(Threat threat, Vector3D pos, Vector3D vel, Vector3D forward, Vector3D gravity,
            Vector3D origin, double maxRange, MyMissileAmmoDefinition def, double horizon)
        {
            double desired = def.DesiredSpeed;
            double desired2 = desired * desired;
            double range2 = maxRange * maxRange;
            int steps = (int)(horizon / MissileStep);

            threat.Path.Add(pos);
            threat.Times.Add(0);

            double t = 0;
            for (int i = 0; i < steps; i++)
            {
                if (vel.LengthSquared() < desired2)
                {
                    if (def.MissileSkipAcceleration)
                        vel = forward * desired;
                    else
                        vel += forward * (def.MissileAcceleration * MissileStep);
                }
                if (vel.LengthSquared() > desired2)
                    vel = Vector3D.Normalize(vel) * desired;

                vel += gravity * MissileStep;

                if (!def.MissilePreserveLaunchMomentum && vel.LengthSquared() > 1e-6)
                    forward = Vector3D.Normalize(vel);

                pos += vel * MissileStep;
                t += MissileStep;
                threat.Path.Add(pos);
                threat.Times.Add(t);

                if ((pos - origin).LengthSquared() >= range2)
                    break;
            }
        }

        /// <summary>
        /// Cherche le premier impact de la trajectoire sur le vaisseau en supposant qu'il garde sa vitesse et son
        /// accélération actuelles, puis calcule l'esquive. Met à jour <see cref="Threat.Level"/>.
        /// </summary>
        public static void Assess(Threat threat, OwnShip ship)
        {
            threat.Level = ThreatLevel.Safe;

            bool found = false;
            ThreatLevel bestLevel = ThreatLevel.Safe;
            double bestTime = double.MaxValue;
            int bestVolume = -1;
            Vector3D bestPoint = Vector3D.Zero;
            Vector3D bestDir = Vector3D.Zero;
            MyCubeGrid bestGrid = null;
            Vector3I bestCell = Vector3I.Zero;

            for (int k = 0; k < ship.Volumes.Count; k++)
            {
                TargetVolume volume = ship.Volumes[k];
                if (!FirstBoxEntry(threat, ship, volume, out double time, out Vector3D entry, out Vector3D dir))
                    continue;

                ThreatLevel level = ThreatLevel.Hit;
                Vector3D point = entry;
                MyCubeGrid grid = null;
                Vector3I hitCell = Vector3I.Zero;

                if (volume.Grid != null)
                {
                    // La boîte englobante contient du vide : on vérifie qu'un bloc est réellement sur le chemin.
                    // RayCastBlocks renvoie la cellule occupée (un cube de la grille), pas l'origine du bloc.
                    double length = volume.LocalBox.Size.Length() + threat.ExtraMargin * 2;
                    Vector3I? cell = volume.Grid.RayCastBlocks(entry, entry + dir * length);
                    if (cell.HasValue)
                    {
                        point = volume.Grid.GridIntegerToWorld(cell.Value);
                        grid = volume.Grid;
                        hitCell = cell.Value;
                    }
                    else
                    {
                        level = ThreatLevel.NearMiss;
                    }
                }

                bool better = !found || level > bestLevel || (level == bestLevel && time < bestTime);
                if (!better)
                    continue;

                found = true;
                bestLevel = level;
                bestTime = time;
                bestVolume = k;
                bestPoint = point;
                bestDir = dir;
                bestGrid = grid;
                bestCell = hitCell;
            }

            if (!found)
                return;

            threat.Level = bestLevel;
            threat.TimeToImpact = bestTime;
            threat.ImpactPoint = bestPoint;
            threat.IncomingDir = bestDir;
            threat.HitGrid = bestGrid;
            threat.HitCell = bestCell;
            ComputeDodge(threat, ship, ship.Volumes[bestVolume]);
        }

        /// <summary>
        /// Premier point où la trajectoire relative entre dans la boîte du volume. Les points renvoyés sont dans le
        /// monde, vaisseau figé à sa position actuelle.
        /// </summary>
        private static bool FirstBoxEntry(Threat threat, OwnShip ship, TargetVolume volume, out double time, out Vector3D entry, out Vector3D dir)
        {
            time = 0;
            entry = dir = Vector3D.Zero;

            BoundingBoxD box = volume.LocalBox;
            if (threat.ExtraMargin > 0)
            {
                Vector3D extra = new Vector3D(threat.ExtraMargin);
                box = new BoundingBoxD(box.Min - extra, box.Max + extra);
            }

            Vector3D previous = Relative(threat, 0, ship, volume);
            for (int i = 1; i < threat.Path.Count; i++)
            {
                Vector3D current = Relative(threat, i, ship, volume);
                Vector3D segment = current - previous;
                double length = segment.Length();
                if (length > 1e-6)
                {
                    Vector3D localStart = Vector3D.Transform(previous, volume.WorldInv);
                    Vector3D localDir = Vector3D.TransformNormal(segment / length, volume.WorldInv);
                    double? hit = box.Intersects(new RayD(localStart, localDir));
                    if (hit.HasValue && hit.Value <= length)
                    {
                        double fraction = hit.Value / length;
                        double t0 = threat.Times[i - 1];
                        time = t0 + (threat.Times[i] - t0) * fraction;
                        dir = segment / length;
                        entry = previous + segment * fraction;
                        return true;
                    }
                }
                previous = current;
            }
            return false;
        }

        /// <summary>Position du tir vue depuis le vaisseau figé : p(t) − déplacement du vaisseau pendant t.</summary>
        private static Vector3D Relative(Threat threat, int index, OwnShip ship, TargetVolume volume)
        {
            double t = threat.Times[index];
            return threat.Path[index] - volume.Velocity * t - ship.Accel * (0.5 * t * t);
        }

        /// <summary>
        /// Esquive : on pousse le vaisseau perpendiculairement au tir, du côté où il passe déjà le plus loin du centre,
        /// jusqu'à sortir de sa trajectoire.
        /// </summary>
        private static void ComputeDodge(Threat threat, OwnShip ship, TargetVolume volume)
        {
            Vector3D along = threat.IncomingDir;
            Vector3D center = Vector3D.Transform(volume.LocalBox.Center, volume.World);

            Vector3D offset = center - threat.ImpactPoint;
            offset -= along * offset.Dot(along);
            double distanceFromLine = offset.Length();

            Vector3D dodge;
            if (distanceFromLine > 0.25)
            {
                dodge = offset / distanceFromLine;
            }
            else
            {
                // Tir pile au centre : n'importe quel côté convient, on prend l'axe du cockpit le plus perpendiculaire.
                Vector3D up = ship.Reference.Up;
                Vector3D right = ship.Reference.Right;
                Vector3D axis = Math.Abs(up.Dot(along)) < Math.Abs(right.Dot(along)) ? up : right;
                dodge = Vector3D.Normalize(axis - along * axis.Dot(along));
                distanceFromLine = 0;
            }

            Vector3D localDodge = Vector3D.TransformNormal(dodge, volume.WorldInv);
            Vector3D half = volume.LocalBox.HalfExtents;
            double extent = Math.Abs(localDodge.X) * half.X + Math.Abs(localDodge.Y) * half.Y + Math.Abs(localDodge.Z) * half.Z
                + threat.ExtraMargin;

            double need = Math.Max(0, extent - distanceFromLine);
            double t = Math.Max(threat.TimeToImpact, 0.05);

            threat.DodgeDir = dodge;
            threat.DodgeDistance = need;
            threat.DodgeAccelRequired = 2 * need / (t * t);
            threat.DodgeAccelAvailable = ship.AvailableAccel(dodge);
        }
    }
}
