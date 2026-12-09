using System.Collections.Generic;
using System.Text;
using UnityEngine;
using BattleOfAges.Crafting;

namespace BattleOfAges.Utils
{
    /// <summary>
    /// Shows a unit's worn Equipment on its rigged model: the gear is merged into the one skinned character mesh
    /// (GearMeshBuilder), so a fully equipped soldier still costs one renderer and one draw call. Lives on the model
    /// root made by RiggedCharacterBuilder; BaseMesh is the character without any slot gear. The knight's sculpted
    /// armour is part of its model, so knights keep their look (only their stats follow the gear).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CharacterGear : MonoBehaviour
    {
        public HumanoidModelBuilder.HumanType Type;
        public SkinnedMeshRenderer Body;
        public Mesh BaseMesh;
        /// <summary>The warlord's horned helm belongs to his outfit: the helmet slot is not drawn.</summary>
        public bool FixedHelmet;
        /// <summary>Built on the knight skeleton (hero, warlord) rather than the villager one.</summary>
        public bool KnightRig;
        /// <summary>A sculpted body (PeasantModelBuilder): the gear is fitted to it, and its distant mesh gets the gear too.</summary>
        public bool OwnFit;
        public Mesh FarBaseMesh;

        private string shown;
        private static readonly StringBuilder Key = new StringBuilder(64);
        private static readonly List<Item> Worn = new List<Item>(6);

        public bool DrawsGear => !Sculpted && Body != null && BaseMesh != null;

        /// <summary>The knight's, the general's and the hero's armour and arms are sculpted into the model: the worn gear is not drawn.</summary>
        public bool Sculpted => RiggedCharacterBuilder.IsSculpted(Type) && Body == null;

        /// <summary>A sculpted model made with a bow in its hands (no sword, no shield).</summary>
        public bool SculptedBow;

        /// <summary>A sculpted model made with the mage's staff in its hand (no sword, no shield).</summary>
        public bool SculptedStaff;

        /// <summary>A sculpted model holds the other weapon than its gear's: it has to be made again (RankModel, other players' units).</summary>
        public bool WrongSculpt => Sculpted && (SculptedBow != HoldsBow || SculptedStaff != (HoldsStaff && !HoldsBow));

        /// <summary>The weapon is a bow: the animation shoots instead of swinging (known even where the gear is not drawn).</summary>
        public bool HoldsBow { get; private set; }

        /// <summary>The weapon is a staff (a mage's): a sculpted model holds one (known even where the gear is not drawn).</summary>
        public bool HoldsStaff { get; private set; }

        /// <summary>Another player's unit: what it is known to wear, with no Equipment of it here.</summary>
        public void Show(List<Item> worn)
        {
            HoldsBow = false;
            HoldsStaff = false;
            foreach (Item item in worn)
            {
                if (!item.IsEmpty && (item.Type == ItemType.Bow || item.Type == ItemType.Crossbow)) HoldsBow = true;
                if (!item.IsEmpty && item.Type == ItemType.Staff) HoldsStaff = true;
            }
            if (!DrawsGear) return;
            Key.Clear();
            foreach (Item item in worn)
                if (!item.IsEmpty && !(FixedHelmet && item.Type == ItemType.Helmet)) Key.Append((int)item.Type).Append(':').Append(item.Level).Append(',');
            string key = Key.ToString();
            if (key == shown && Body.sharedMesh != null) return;
            shown = key;
            Worn.Clear();
            foreach (Item item in worn)
                if (!item.IsEmpty && !(FixedHelmet && item.Type == ItemType.Helmet)) Worn.Add(item);
            Put(key);
        }

        private void Put(string key)
        {
            Mesh near = Worn.Count == 0 ? BaseMesh : GearMeshBuilder.Compose(this, BaseMesh, Worn, key);
            if (FarBaseMesh == null) { SkinnedMeshLod.SetMesh(Body, near); return; }
            if (lod == null) lod = GetComponent<SkinnedMeshLod>();
            Mesh far = Worn.Count == 0 ? FarBaseMesh : GearMeshBuilder.Compose(this, FarBaseMesh, Worn, key);
            if (lod != null) lod.SetMeshes(near, far);
            else SkinnedMeshLod.SetMesh(Body, near);
        }

        private SkinnedMeshLod lod;

        public void Show(Equipment equipment)
        {
            HoldsBow = equipment != null && equipment.HasShooter;
            HoldsStaff = equipment != null && equipment.HasStaff;
            if (!DrawsGear) return;
            Worn.Clear();
            Key.Clear();
            foreach (EquipSlot slot in ItemTypeNames.Slots)
            {
                Item item = equipment != null ? equipment[slot] : Item.None;
                if (item.IsEmpty || (FixedHelmet && slot == EquipSlot.Helmet)) continue;
                Worn.Add(item);
                Key.Append((int)item.Type).Append(':').Append(item.Level).Append(',');
            }
            string key = Key.ToString();
            if (key == shown && Body.sharedMesh != null) return;
            shown = key;
            Put(key);
        }
    }
}
