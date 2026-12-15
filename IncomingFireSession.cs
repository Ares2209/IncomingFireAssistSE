using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.Game.GUI;
using Sandbox.Game.Weapons;
using Sandbox.ModAPI;
using VRage.Audio;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.Input;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace IncomingFireAssist
{
    /// <summary>
    /// À chaque tick : lit les projectiles et missiles proches, prédit leur trajectoire, détecte ceux qui vont toucher
    /// le vaisseau contrôlé, dessine les trajectoires en rouge et affiche les alertes sur le HUD.
    /// </summary>
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class IncomingFireSession : MySessionComponentBase
    {
        private const string LogPrefix = "[IncomingFireAssist] ";
        private const int HudInterval = 6;

        private static readonly MyStringId ThreatLine = MyStringId.GetOrCompute("WeaponLaserIgnoreDepth");
        private static readonly MyStringId SafeLine = MyStringId.GetOrCompute("WeaponLaser");

        private static readonly Vector4 HitColor = new Vector4(1f, 0.05f, 0.05f, 1f);
        private static readonly Vector4 NearMissColor = new Vector4(1f, 0.45f, 0f, 0.9f);
        private static readonly Vector4 SafeColor = new Vector4(0.6f, 0f, 0f, 0.35f);
        private static readonly Vector4 PastColor = new Vector4(0.5f, 0.1f, 0.1f, 0.2f);

        // Cellule de la grille qui va être touchée.
        private static readonly Color CellColor = new Color(255, 220, 0);

        // Railgun : violet, du plus vif (va toucher) au plus pâle (passe à côté).
        private static readonly Vector4 RailHitColor = new Vector4(0.8f, 0.1f, 1f, 1f);
        private static readonly Vector4 RailNearMissColor = new Vector4(0.65f, 0.25f, 1f, 0.9f);
        private static readonly Vector4 RailSafeColor = new Vector4(0.5f, 0f, 0.8f, 0.5f);
        private static readonly Vector4 RailPastColor = new Vector4(0.4f, 0.1f, 0.6f, 0.25f);

        // Le jeu ne publie pas la liste des projectiles proprement (MyProjectileInfo inverse Position et Origin) :
        // on lit directement son tableau interne.
        private static readonly FieldInfo ProjectileArrayField =
            typeof(MyProjectiles).GetField("m_projectiles", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo ProjectileCountField =
            typeof(MyProjectiles).GetField("m_projectileCount", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly Comparison<Threat> ByPriority = (a, b) =>
        {
            // Railgun en premier, quoi qu'il arrive : visible même dans un tir de barrage.
            int railgun = b.Railgun.CompareTo(a.Railgun);
            if (railgun != 0)
                return railgun;
            int level = b.Level.CompareTo(a.Level);
            if (level != 0)
                return level;
            if (a.Level >= ThreatLevel.NearMiss)
                return a.TimeToImpact.CompareTo(b.TimeToImpact);
            return a.Distance.CompareTo(b.Distance);
        };

        private readonly OwnShip ship = new OwnShip();
        private readonly List<Threat> threats = new List<Threat>();
        private readonly List<Threat> pool = new List<Threat>();
        private readonly List<MyEntity> missileBuffer = new List<MyEntity>();
        private readonly List<IMyHudNotification> notifications = new List<IMyHudNotification>();
        private readonly Dictionary<MyDefinitionBase, string> names = new Dictionary<MyDefinitionBase, string>();
        private readonly StringBuilder text = new StringBuilder();
        private readonly HashSet<(long, Vector3I)> drawnCells = new HashSet<(long, Vector3I)>();

        private int tick;
        private int lastAlertCount;
        private int lastSoundTick = -1000;
        private bool failed;

        public override void UpdateAfterSimulation()
        {
            if (failed)
                return;

            try
            {
                Update();
            }
            catch (Exception e)
            {
                failed = true;
                ReleaseThreats();
                MyLog.Default.WriteLineAndConsole(LogPrefix + "désactivé suite à une erreur : " + e);
                MyAPIGateway.Utilities?.ShowNotification("IncomingFireAssist : erreur, plugin désactivé (voir SpaceEngineers.log)", 5000, MyFontEnum.Red);
            }
        }

        public override void Draw()
        {
            if (failed || threats.Count == 0)
                return;

            try
            {
                DrawThreats();
            }
            catch (Exception e)
            {
                failed = true;
                MyLog.Default.WriteLineAndConsole(LogPrefix + "erreur de dessin : " + e);
            }
        }

        protected override void UnloadData()
        {
            foreach (IMyHudNotification notification in notifications)
                notification.Hide();
            notifications.Clear();
            threats.Clear();
            pool.Clear();
            names.Clear();
        }

        private void Update()
        {
            tick++;
            CheckToggleKey();
            ReleaseThreats();

            if (!Settings.Enabled || MyAPIGateway.Utilities == null || MyAPIGateway.Utilities.IsDedicated)
                return;

            if (!ship.Update(tick))
                return;

            ScanProjectiles();
            ScanMissiles();
            threats.Sort(ByPriority);

            if (tick % HudInterval == 0)
                UpdateHud();
        }

        private void CheckToggleKey()
        {
            VRage.ModAPI.IMyInput input = MyAPIGateway.Input;
            if (input == null || MyAPIGateway.Gui == null || MyAPIGateway.Gui.ChatEntryVisible || MyAPIGateway.Gui.IsCursorVisible)
                return;

            if (input.IsAnyCtrlKeyPressed() && input.IsAnyShiftKeyPressed() && input.IsNewKeyPressed(MyKeys.T))
            {
                Settings.Enabled = !Settings.Enabled;
                MyAPIGateway.Utilities.ShowNotification(
                    "Assistance d'esquive : " + (Settings.Enabled ? "ACTIVÉE" : "désactivée"),
                    2000,
                    Settings.Enabled ? MyFontEnum.Green : MyFontEnum.Red);
            }
        }

        #region Scan

        private void ScanProjectiles()
        {
            MyProjectiles projectiles = MyProjectiles.Static;
            if (projectiles == null)
                return;

            double scan2 = Settings.ScanRange * Settings.ScanRange;
            Vector3D center = ship.Sphere.Center;

            if (ProjectileArrayField?.GetValue(projectiles) is MyProjectile[] array && ProjectileCountField?.GetValue(projectiles) is int count)
            {
                count = Math.Min(count, array.Length);
                for (int i = 0; i < count; i++)
                {
                    ref MyProjectile projectile = ref array[i];
                    Vector3D position = projectile.Position;
                    if (Vector3D.DistanceSquared(position, center) > scan2)
                        continue;
                    if (ship.IsOwn(projectile.OwnerEntity) || ship.IsOwn(projectile.OwnerEntityAbsolute))
                        continue;

                    EvaluateProjectile(position, projectile.Velocity, projectile.CachedGravity, projectile.Origin,
                        projectile.MaxTrajectory, projectile.ProjectileAmmoDefinition);
                }
                return;
            }

            // Repli si le jeu renomme ses champs internes : API publique, dont Position et Origin sont inversés.
            int total = projectiles.GetAllProjectileCount();
            for (int i = 0; i < total; i++)
            {
                MyProjectileInfo info = projectiles.GetProjectile(i);
                Vector3D position = info.Position;
                Vector3D origin = info.Origin;
                if (info.Velocity.Dot(position - origin) < 0)
                {
                    Vector3D swap = position;
                    position = origin;
                    origin = swap;
                }

                if (Vector3D.DistanceSquared(position, center) > scan2)
                    continue;
                if (ship.IsOwn(info.OwnerEntity) || ship.IsOwn(info.OwnerEntityAbsolute))
                    continue;

                EvaluateProjectile(position, info.Velocity, info.CachedGravity, origin, info.MaxTrajectory,
                    info.ProjectileAmmoDefinition as MyProjectileAmmoDefinition);
            }
        }

        private void EvaluateProjectile(Vector3D position, Vector3D velocity, Vector3D gravity, Vector3D origin, float maxTrajectory, MyProjectileAmmoDefinition ammo)
        {
            if (ammo == null)
                return;

            // Assis : tout sauf les gatlings et les tourelles intérieures. Pas assis : seulement celles-ci.
            bool standing = Array.IndexOf(Settings.StandingAmmoSubtypes, ammo.Id.SubtypeName) >= 0;
            if (standing == ship.Seated)
                return;

            double duration = Predictor.TimeToRangeLimit(position, velocity, gravity, origin, maxTrajectory, Settings.Horizon);
            if (duration <= 0)
                return;

            bool heavy = ammo.ProjectileExplosionRadius > 0
                || ammo.ProjectileMassDamage + ammo.ProjectileExplosionDamage >= Settings.HeavyDamageThreshold;
            double blast = Math.Max(0, ammo.ProjectileExplosionRadius);

            Vector3D relAccel = gravity - ship.Accel;
            bool mayReach = Predictor.MayReach(position, velocity - ship.Velocity, relAccel, duration, ship.Sphere, blast);
            if (!mayReach && !(heavy && Settings.DrawSafeHeavyTrajectories))
                return;

            Threat threat = Rent();
            threat.Heavy = heavy;
            threat.Name = NameOf(ammo);
            threat.Origin = origin;
            threat.ExtraMargin = blast;
            threat.Distance = Vector3D.Distance(position, ship.Sphere.Center);
            Predictor.BallisticPath(threat, position, velocity, gravity, duration, fineSampling: relAccel.LengthSquared() > 0.25);

            if (mayReach)
                Predictor.Assess(threat, ship);

            if (threat.Level == ThreatLevel.Safe && !heavy)
            {
                pool.Add(threat);
                return;
            }

            threats.Add(threat);
        }

        private void ScanMissiles()
        {
            // Missiles, obus d'artillerie et railguns ne sont affichés qu'assis dans un siège.
            MyMissiles missiles = MyMissiles.Static;
            if (missiles == null || !ship.Seated)
                return;

            BoundingSphereD sphere = new BoundingSphereD(ship.Sphere.Center, Settings.ScanRange);
            missileBuffer.Clear();
            missiles.GetAllMissilesInSphere(ref sphere, missileBuffer);

            foreach (MyEntity entity in missileBuffer)
            {
                if (!(entity is MyMissile missile) || missile.MarkedForClose || missile.Closed)
                    continue;
                if (!(missile.AmmoDefinition is MyMissileAmmoDefinition def))
                    continue;
                if (ship.IsOwn(missile.LauncherId))
                    continue;

                EvaluateMissile(missile, def);
            }
        }

        private void EvaluateMissile(MyMissile missile, MyMissileAmmoDefinition def)
        {
            Vector3D position = missile.PositionComp.GetPosition();
            Vector3D velocity = missile.LinearVelocity;
            Vector3D gravity = def.MissileGravityEnabled && !def.CanSeek
                ? (Vector3D)MyGravityProviderSystem.CalculateNaturalGravityInPoint(position)
                : Vector3D.Zero;

            Threat threat = Rent();
            threat.IsMissile = true;
            threat.Heavy = true;
            threat.Guided = def.CanSeek;
            threat.Railgun = def.Id.SubtypeName.IndexOf(Settings.RailgunAmmoKeyword, StringComparison.OrdinalIgnoreCase) >= 0;
            threat.Name = NameOf(def);
            threat.Origin = missile.Origin;
            threat.ExtraMargin = Math.Max(0, def.MissileExplosionRadius);
            threat.Distance = Vector3D.Distance(position, ship.Sphere.Center);

            Predictor.MissilePath(threat, position, velocity, missile.WorldMatrix.Forward, gravity, missile.Origin,
                missile.MaxTrajectory, def, Settings.Horizon);
            Predictor.Assess(threat, ship);

            if (threat.Guided && threat.Level < ThreatLevel.Hit && IsGuidedAtUs(missile, def, position, velocity, out double eta))
            {
                Vector3D toShip = Vector3D.Normalize(ship.Sphere.Center - position);
                threat.Level = ThreatLevel.GuidedLock;
                threat.TimeToImpact = eta;
                threat.IncomingDir = toShip;
                threat.ImpactPoint = ship.Sphere.Center - toShip * ship.Sphere.Radius;
                threat.DodgeDistance = 0;
            }

            threats.Add(threat);
        }

        /// <summary>
        /// En solo (ou sur le serveur) la cible verrouillée est connue. En multijoueur le client ne l'a pas :
        /// on considère le missile « sur nous » s'il s'approche à l'intérieur du cône de guidage.
        /// </summary>
        private bool IsGuidedAtUs(MyMissile missile, MyMissileAmmoDefinition def, Vector3D position, Vector3D velocity, out double eta)
        {
            eta = 0;
            Vector3D toShip = ship.Sphere.Center - position;
            double distance = toShip.Length();
            if (distance < 1e-3)
                return true;
            toShip /= distance;

            Vector3D relative = velocity - ship.Velocity;
            double closing = relative.Dot(toShip);
            eta = closing > 1 ? Math.Max(0, distance - ship.Sphere.Radius) / closing : double.PositiveInfinity;

            var lockedGrid = missile.SeekingTargetGrid;
            if (lockedGrid != null)
                return ship.IsOwn(lockedGrid.EntityId);

            if (closing <= 1)
                return false;
            if (def.GuidanceRange > 0 && distance > def.GuidanceRange + ship.Sphere.Radius + missile.MaxTrajectory)
                return false;

            double cosAngle = closing / Math.Max(relative.Length(), 1e-6);
            return cosAngle >= Math.Cos(MathHelper.ToRadians(Settings.GuidedConeDegrees));
        }

        #endregion

        #region HUD

        private void UpdateHud()
        {
            int line = 0;
            int lightHits = 0;
            double firstLight = double.MaxValue;
            Threat lightSample = null;
            int dangerousHeavy = 0;

            foreach (Threat threat in threats)
            {
                if (threat.Level == ThreatLevel.Safe)
                    continue; // les railguns passent devant même sans danger : on ne peut pas s'arrêter au premier

                if (!threat.Heavy)
                {
                    if (threat.Level >= ThreatLevel.Hit)
                    {
                        lightHits++;
                        if (threat.TimeToImpact < firstLight)
                        {
                            firstLight = threat.TimeToImpact;
                            lightSample = threat;
                        }
                    }
                    continue;
                }

                if (threat.IsDangerous)
                    dangerousHeavy++;

                if (line < Settings.MaxHudLines - 1)
                    ShowLine(line++, Describe(threat), threat.IsDangerous ? MyFontEnum.Red : MyFontEnum.White);
            }

            if (lightHits > 0)
            {
                text.Clear();
                text.Append("ATTENTION : ").Append(lightHits).Append(lightHits > 1 ? " tirs légers vont toucher" : " tir léger va toucher")
                    .Append(" (premier dans ").Append(firstLight.ToString("0.0")).Append(" s)");
                if (lightSample != null)
                    text.Append(" | vient de ").Append(Words(-lightSample.IncomingDir)).Append(" | esquive ").Append(Words(lightSample.DodgeDir));
                ShowLine(line, text.ToString(), MyFontEnum.Red);
            }

            if (Settings.AlertSound && dangerousHeavy > lastAlertCount && tick - lastSoundTick > 60)
            {
                MyGuiAudio.PlaySound(MyGuiSounds.HudUnable);
                lastSoundTick = tick;
            }
            lastAlertCount = dangerousHeavy;
        }

        private string Describe(Threat threat)
        {
            text.Clear();
            string eta = threat.TimeToImpact.ToString("0.0");
            string distance = threat.Distance.ToString("0");

            switch (threat.Level)
            {
                case ThreatLevel.GuidedLock:
                    text.Append("ATTENTION ! ").Append(threat.Name).Append(" GUIDÉ sur toi : ~").Append(eta).Append(" s (")
                        .Append(distance).Append(" m) | vient de ").Append(Words(-threat.IncomingDir))
                        .Append(" | abats-le ou leurre-le");
                    break;

                case ThreatLevel.Hit:
                    text.Append("ATTENTION ! ").Append(threat.Name).Append(" va te toucher dans ").Append(eta).Append(" s (")
                        .Append(distance).Append(" m) | vient de ").Append(Words(-threat.IncomingDir))
                        .Append(" | esquive ").Append(Words(threat.DodgeDir)).Append(' ')
                        .Append(threat.DodgeDistance.ToString("0")).Append(" m");
                    AppendFeasibility(threat);
                    break;

                default:
                    text.Append(threat.Name).Append(" frôle le vaisseau dans ").Append(eta).Append(" s (")
                        .Append(distance).Append(" m) | vient de ").Append(Words(-threat.IncomingDir));
                    break;
            }

            return text.ToString();
        }

        private void AppendFeasibility(Threat threat)
        {
            text.Append(" (").Append(threat.DodgeAccelRequired.ToString("0.0")).Append(" m/s²");
            if (!double.IsNaN(threat.DodgeAccelAvailable))
            {
                text.Append(", dispo ").Append(threat.DodgeAccelAvailable.ToString("0.0"));
                if (threat.DodgeAccelRequired > threat.DodgeAccelAvailable)
                    text.Append(" : TROP TARD, encaisse !");
            }
            text.Append(')');
        }

        private void ShowLine(int index, string message, string font)
        {
            while (notifications.Count <= index)
                notifications.Add(MyAPIGateway.Utilities.CreateNotification(string.Empty, 0, MyFontEnum.White));

            IMyHudNotification notification = notifications[index];
            notification.Text = message;
            notification.Font = font;
            // Réaffichée tous les HudInterval ticks : disparaît d'elle-même quand la menace n'existe plus.
            notification.AliveTime = HudInterval * 1000 / 60 + 100;
            notification.Show();
        }

        /// <summary>Exprime une direction du monde par rapport au cockpit : « ARRIÈRE-GAUCHE », « HAUT »…</summary>
        private string Words(Vector3D direction)
        {
            if (direction.LengthSquared() < 1e-9)
                return "?";
            direction.Normalize();

            MatrixD reference = ship.Reference;
            double forward = direction.Dot(reference.Forward);
            double right = direction.Dot(reference.Right);
            double up = direction.Dot(reference.Up);

            string result = null;
            double best = Math.Max(Math.Abs(forward), Math.Max(Math.Abs(right), Math.Abs(up)));
            const double threshold = 0.38;

            void Add(double value, string positive, string negative)
            {
                if (Math.Abs(value) < threshold && Math.Abs(value) < best)
                    return;
                string word = value >= 0 ? positive : negative;
                result = result == null ? word : result + "-" + word;
            }

            Add(forward, "AVANT", "ARRIÈRE");
            Add(right, "DROITE", "GAUCHE");
            Add(up, "HAUT", "BAS");
            return result ?? "?";
        }

        private string NameOf(MyDefinitionBase def)
        {
            if (!names.TryGetValue(def, out string name))
            {
                name = def.DisplayNameText;
                if (string.IsNullOrWhiteSpace(name))
                    name = def.Id.SubtypeName;
                names[def] = name;
            }
            return name;
        }

        #endregion

        #region Dessin

        private void DrawThreats()
        {
            IMyCamera camera = MyAPIGateway.Session?.Camera;
            if (camera == null)
                return;
            Vector3D eye = camera.WorldMatrix.Translation;

            int drawn = 0;
            drawnCells.Clear();
            foreach (Threat threat in threats)
            {
                if (drawn >= Settings.MaxDrawnTrajectories)
                    break;
                if (threat.Level == ThreatLevel.Safe && !Settings.DrawSafeHeavyTrajectories)
                    continue;
                if (threat.Path.Count < 2)
                    continue;

                bool danger = threat.Level >= ThreatLevel.NearMiss;
                Vector4 color;
                MyStringId material;
                float width;
                if (threat.Railgun)
                {
                    // Violet, plus épais et visible à travers les blocs pour ressortir dans un tir de barrage.
                    color = threat.IsDangerous ? RailHitColor : danger ? RailNearMissColor : RailSafeColor;
                    material = ThreatLine;
                    width = 1.5f;
                }
                else
                {
                    color = threat.IsDangerous ? HitColor : danger ? NearMissColor : SafeColor;
                    material = danger ? ThreatLine : SafeLine;
                    width = threat.Heavy ? 1f : 0.5f;
                }

                // Le chemin déjà parcouru, très pâle, pour voir d'où vient le tir.
                if (threat.Heavy)
                    DrawSegment(SafeLine, threat.Railgun ? RailPastColor : PastColor, threat.Origin, threat.Path[0], eye, 0.5f);

                // La trajectoire à venir jusqu'à la fin de portée.
                if (threat.Straight)
                {
                    DrawSegment(material, color, threat.Path[0], threat.Path[threat.Path.Count - 1], eye, width);
                }
                else
                {
                    int step = Math.Max(1, threat.Path.Count / 40);
                    for (int i = 0; i < threat.Path.Count - 1; i += step)
                    {
                        int next = Math.Min(i + step, threat.Path.Count - 1);
                        DrawSegment(material, color, threat.Path[i], threat.Path[next], eye, width);
                    }
                }

                // Une seule fois par cellule, même si plusieurs tirs la visent.
                if (threat.Level == ThreatLevel.Hit && threat.HitGrid != null && drawnCells.Add((threat.HitGrid.EntityId, threat.HitCell)))
                    DrawCell(threat.HitGrid, threat.HitCell, eye);

                drawn++;
            }
        }

        /// <summary>
        /// Encadre en jaune la cellule de la grille (un cube de 2,5 m ou 0,5 m) qui va être touchée, et non le bloc
        /// entier. Recalculée à chaque image pour suivre la grille, visible à travers les blocs.
        /// </summary>
        private static void DrawCell(MyCubeGrid grid, Vector3I cell, Vector3D eye)
        {
            if (grid.Closed || grid.MarkedForClose)
                return;

            MatrixD matrix = grid.WorldMatrix;
            matrix.Translation = grid.GridIntegerToWorld(cell);

            // Légèrement plus grand que la cellule pour ne pas se confondre avec les faces du bloc.
            double half = grid.GridSize * 0.52;
            BoundingBoxD box = new BoundingBoxD(new Vector3D(-half), new Vector3D(half));
            Color color = CellColor;
            float lineWidth = (float)Math.Max(0.02, Vector3D.Distance(eye, matrix.Translation) * 0.0015);

            MySimpleObjectDraw.DrawTransparentBox(ref matrix, ref box, ref color, MySimpleObjectRasterizer.Wireframe, 1,
                lineWidth, null, ThreatLine, blendType: MyBillboard.BlendTypeEnum.AdditiveTop);
        }

        private static void DrawSegment(MyStringId material, Vector4 color, Vector3D from, Vector3D to, Vector3D eye, float width)
        {
            Vector3D direction = to - from;
            double length = direction.Length();
            if (length < 0.01)
                return;
            direction /= length;

            // Épaisseur proportionnelle à la distance à la caméra pour rester visible de près comme de loin.
            double along = MathHelper.Clamp((eye - from).Dot(direction), 0, length);
            double distance = Vector3D.Distance(eye, from + direction * along);
            float thickness = (float)Math.Max(0.04, distance * 0.0012) * width;

            MyTransparentGeometry.AddLineBillboard(material, color, from, (Vector3)direction, (float)length, thickness);
        }

        #endregion

        private Threat Rent()
        {
            Threat threat;
            if (pool.Count > 0)
            {
                threat = pool[pool.Count - 1];
                pool.RemoveAt(pool.Count - 1);
            }
            else
            {
                threat = new Threat();
            }
            threat.Reset();
            return threat;
        }

        private void ReleaseThreats()
        {
            pool.AddRange(threats);
            threats.Clear();
        }
    }
}
