//-----------------------------------------------------------------------
// <copyright file="CharacterModel.cs" company="Starlight-Technology">
//     Author:  
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using ROH.StandardModels.Character.PlayerStatus;
using ROH.StandardModels.Character.Position;

using System;
using System.Collections.Generic;

namespace ROH.StandardModels.Character
{
    public class CharacterModel
    {
        public CharacterModel()
        {
        }

        public CharacterModel(
            long id,
            Guid guidAccount,
            long? idGuild,
            long? idKingdom,
            Guid guid,
            string name,
            Race race)
        {
            Id = id;
            GuidAccount = guidAccount;
            IdGuild = idGuild;
            IdKingdom = idKingdom;
            Guid = guid;
            Name = name;
            Race = race;
        }

        public virtual AttackStatus AttackStatus { get; set; } = new AttackStatus();

        public DateTime DateCreated { get; set; }

        public virtual DefenseStatus DefenseStatus { get; set; } = new DefenseStatus();

        public virtual EquippedItems EquippedItems { get; set; } = new EquippedItems();

        public Guid Guid { get; set; }

        public Guid GuidAccount { get; set; }

        public long Id { get; set; }

        public long? IdGuild { get; set; }

        public long? IdKingdom { get; set; }

        public virtual ICollection<CharacterInventory> Inventory { get; set; } = new HashSet<CharacterInventory>();

        public string Name { get; set; } = string.Empty;

        public virtual PlayerPositionModel? PlayerPosition { get; set; }

        public Race Race { get; set; }

        public virtual ICollection<CharacterSkill> Skills { get; set; } = new HashSet<CharacterSkill>();

        public virtual Status Status { get; set; } = new Status();
    }
}
