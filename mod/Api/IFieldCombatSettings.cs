namespace Metaphor.FieldCombat.Api;

public enum SquadBattleAmbush { Default, Never, Always }

public interface IFieldCombatSettings
{
    bool SetPersonalDamage(bool enabled);
    bool SetCompanionDamage(int? maximumHp);
    bool SetForcedSquadBattlesBlocked(bool enabled) => !enabled;
    bool SetSquadBattleAmbush(SquadBattleAmbush mode) => mode switch
    {
        SquadBattleAmbush.Default => SetForcedSquadBattlesBlocked(false),
        SquadBattleAmbush.Never => SetForcedSquadBattlesBlocked(true),
        _ => false,
    };
}
