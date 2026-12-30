using System;
using Hkmp.Api.Command.Client;
using UnityEngine;
using Scenes = UnityEngine.SceneManagement.SceneManager;

namespace OriLink;

internal sealed partial class MotionSync
{
    private ushort repairRequest;
    private float repairUntil;

    // The old client could defeat False Knight together and only save the flag for the room owner.
    // Require an explicit request and a witness. Loading a more advanced partner's profile grants nothing.
    private sealed class KnightRepair : IClientCommand
    {
        public string Trigger => "/orifk";
        public string[] Aliases => Array.Empty<string>();
        private readonly MotionSync sync;

        internal KnightRepair(MotionSync sync) => this.sync = sync;

        public void Execute(string[] arguments)
        {
            var pd = PlayerData.instance;
            if (!sync.SharedBosses || pd == null || !sync.CanRepairHere())
            {
                sync.api.UiManager.ChatBox.AddMessage("OriLink · 请和通关假骑士的队友一起回到德特茅斯。");
                return;
            }
            if (pd.falseKnightDefeated)
            {
                sync.api.UiManager.ChatBox.AddMessage("OriLink · 已记录假骑士的胜利。");
                return;
            }
            if (!pd.hornet1Defeated)
            {
                sync.api.UiManager.ChatBox.AddMessage("OriLink · 旧档补领奖励需已击败苍绿之径的大黄蜂。");
                return;
            }
            sync.repairUntil = Time.unscaledTime + 5;
            sync.SendAction(new RoomAction { Kind = RoomActionKind.CheckKnight, Token = ++sync.repairRequest });
            sync.api.UiManager.ChatBox.AddMessage("OriLink · 正在核对同房间队友的假骑士记录。");
        }
    }

    private bool CanRepairHere() => Scenes.GetActiveScene().name == "Town" && HeroController.SilentInstance &&
        !HeroController.SilentInstance.cState.transitioning && PlayerData.instance.health > 0 &&
        (bool)Access.Field(bridge.GetType(), "growthReady81").GetValue(bridge) &&
        (bool)Access.Field(bridge.GetType(), "route84").GetValue(bridge);

    private void ReceiveKnightRepair(RoomAction action)
    {
        if (!SharedBosses || !CanRepairHere()) return;
        var pd = PlayerData.instance;
        if (action.Kind == RoomActionKind.CheckKnight)
        {
            if (pd.falseKnightDefeated)
                SendAction(new RoomAction { Kind = RoomActionKind.ConfirmKnight, Token = action.Token, Target = action.Player });
            return;
        }
        if (action.Token != repairRequest || Time.unscaledTime >= repairUntil || !pd.hornet1Defeated || pd.falseKnightDefeated) return;
        repairUntil = 0;
        pd.SetBool("falseKnightDefeated", true);
        changedSave();
        api.UiManager.ChatBox.AddMessage("OriLink · 已补记假骑士胜利，请坐长椅保存。");
        Debug.Log("[OriLink] Restored missing False Knight victory at player request");
    }
}
