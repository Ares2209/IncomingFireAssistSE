using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRageMath;

namespace IncomingFireAssist
{
    /// <summary>Un volume à protéger : une grille du vaisseau, ou le personnage à pied.</summary>
    internal struct TargetVolume
    {
        public MyEntity Entity;

        /// <summary>Null pour un personnage.</summary>
        public MyCubeGrid Grid;

        public MatrixD World;
        public MatrixD WorldInv;

        /// <summary>Boîte englobante locale, déjà agrandie de <see cref="Settings.HitMargin"/>.</summary>
        public BoundingBoxD LocalBox;

        public Vector3D Velocity;
    }

    /// <summary>
    /// Ce que le joueur contrôle (vaisseau et ses sous-grilles, ou personnage) : volumes, vitesse,
    /// accélération estimée et poussée disponible.
    /// </summary>
    internal sealed class OwnShip
    {
        public readonly List<TargetVolume> Volumes = new List<TargetVolume>();

        /// <summary>Entités qui nous appartiennent : leurs tirs sont ignorés.</summary>
        public readonly HashSet<long> OwnIds = new HashSet<long>();

        public BoundingSphereD Sphere;
        public Vector3D Velocity;

        /// <summary>Accélération actuelle, lissée. Prolonge le mouvement « dans la continuité ».</summary>
        public Vector3D Accel;

        /// <summary>Orientation du cockpit (ou de la caméra à pied), pour les mots AVANT / GAUCHE / HAUT…</summary>
        public MatrixD Reference;

        public IMyShipController Controller;
        public MyCubeGrid MainGrid;

        /// <summary>Le personnage est assis dans un siège (cockpit, siège passager, poste de contrôle).</summary>
        public bool Seated;

        private readonly List<IMyCubeGrid> grids = new List<IMyCubeGrid>();
        private readonly List<IMyThrust> thrusters = new List<IMyThrust>();
        private long lastMainId;
        private Vector3D lastVelocity;
        private int nextThrusterRefresh;

        public bool Update(int tick)
        {
            Volumes.Clear();
            OwnIds.Clear();
            grids.Clear();
            Controller = null;
            MainGrid = null;
            Seated = false;

            IMySession session = MyAPIGateway.Session;
            IMyPlayer player = session?.Player;
            if (player == null)
                return false;

            if (player.Character != null)
                OwnIds.Add(player.Character.EntityId);

            IMyEntity controlled = session.ControlledObject?.Entity;

            // Assis = le personnage est rattaché à un siège, même s'il pilote une tourelle depuis ce siège.
            Seated = player.Character?.Parent is IMyCockpit || controlled is IMyCockpit;
            MyEntity main;

            if (controlled is IMyCubeBlock block && block.CubeGrid != null)
            {
                MainGrid = (MyCubeGrid)block.CubeGrid;
                Controller = block as IMyShipController;
                Reference = block.WorldMatrix;
                main = MainGrid;

                IMyGridGroupData group = block.CubeGrid.GetGridGroup(GridLinkTypeEnum.Physical);
                if (group != null)
                    group.GetGrids(grids);
                if (grids.Count == 0)
                    grids.Add(block.CubeGrid);

                foreach (IMyCubeGrid grid in grids)
                {
                    OwnIds.Add(grid.EntityId);
                    AddVolume((MyEntity)grid, (MyCubeGrid)grid);
                }
            }
            else if (controlled is IMyCharacter character)
            {
                main = (MyEntity)character;
                Reference = session.Camera?.WorldMatrix ?? main.WorldMatrix;
                OwnIds.Add(main.EntityId);
                AddVolume(main, null);
            }
            else
            {
                return false;
            }

            if (Volumes.Count == 0)
                return false;

            BoundingBoxD box = BoundingBoxD.CreateInvalid();
            foreach (TargetVolume volume in Volumes)
                box.Include(volume.Entity.PositionComp.WorldAABB);
            Sphere = BoundingSphereD.CreateFromBoundingBox(box);

            UpdateMotion(main);

            if (tick >= nextThrusterRefresh || main.EntityId != lastMainId)
            {
                RefreshThrusters();
                nextThrusterRefresh = tick + 60;
            }

            lastMainId = main.EntityId;
            return true;
        }

        public bool IsOwn(IMyEntity entity)
        {
            if (entity == null)
                return false;
            if (OwnIds.Contains(entity.EntityId))
                return true;
            IMyEntity top = entity.GetTopMostParent();
            return top != null && OwnIds.Contains(top.EntityId);
        }

        public bool IsOwn(long entityId)
        {
            if (entityId == 0)
                return false;
            if (OwnIds.Contains(entityId))
                return true;
            return MyEntities.TryGetEntityById(entityId, out MyEntity entity) && IsOwn(entity);
        }

        /// <summary>Accélération (m/s²) que les propulseurs peuvent donner dans <paramref name="dir"/>, NaN si inconnue.</summary>
        public double AvailableAccel(Vector3D dir)
        {
            if (MainGrid == null || thrusters.Count == 0)
                return double.NaN;

            double mass = Controller != null ? Controller.CalculateShipMass().PhysicalMass : (MainGrid.Physics?.Mass ?? 0);
            if (mass <= 0)
                return double.NaN;

            double force = 0;
            foreach (IMyThrust thruster in thrusters)
            {
                if (thruster.Closed || !thruster.IsWorking)
                    continue;

                // Un propulseur pousse la grille vers l'arrière de son bloc (MyThrust.ThrustForce = -Forward).
                double alignment = thruster.WorldMatrix.Backward.Dot(dir);
                if (alignment > 0)
                    force += thruster.MaxEffectiveThrust * alignment;
            }

            return force / mass;
        }

        private void AddVolume(MyEntity entity, MyCubeGrid grid)
        {
            BoundingBox local = entity.PositionComp.LocalAABB;
            Vector3D margin = new Vector3D(Settings.HitMargin);

            Volumes.Add(new TargetVolume
            {
                Entity = entity,
                Grid = grid,
                World = entity.PositionComp.WorldMatrixRef,
                WorldInv = entity.PositionComp.WorldMatrixNormalizedInv,
                LocalBox = new BoundingBoxD((Vector3D)local.Min - margin, (Vector3D)local.Max + margin),
                Velocity = entity.Physics?.LinearVelocity ?? Vector3.Zero,
            });
        }

        private void UpdateMotion(MyEntity main)
        {
            Velocity = main.Physics?.LinearVelocity ?? Vector3.Zero;

            if (main.EntityId != lastMainId)
            {
                Accel = Vector3D.Zero;
                lastVelocity = Velocity;
                return;
            }

            Vector3D raw = (Velocity - lastVelocity) * 60.0;
            lastVelocity = Velocity;

            // Les chocs et téléportations donnent des valeurs absurdes : on les ignore.
            if (raw.LengthSquared() > 200.0 * 200.0)
                return;

            Accel = Accel * 0.85 + raw * 0.15;
            if (Accel.LengthSquared() < 0.05 * 0.05)
                Accel = Vector3D.Zero;
        }

        private void RefreshThrusters()
        {
            thrusters.Clear();
            foreach (IMyCubeGrid grid in grids)
            {
                foreach (MyCubeBlock block in ((MyCubeGrid)grid).GetFatBlocks())
                {
                    if (block is IMyThrust thruster)
                        thrusters.Add(thruster);
                }
            }
        }
    }
}
