# OriLink · 奥日 × 空洞骑士联机版

和朋友一起用奥日探索圣巢。两人各自保存能力、装备和进度，进入同一房间后可以合打敌人和 Boss，看见彼此的动作与技能特效，还能在战斗中救起倒地的队友。

**[下载 Windows x64 安装包 · 0.3.0](https://github.com/WingsOfDarkness/OriLink/releases/download/v0.3.0/OriLink-0.3.0-Windows.zip)**　·　[版本说明](https://github.com/WingsOfDarkness/OriLink/releases/latest)　·　[反馈问题](https://github.com/WingsOfDarkness/OriLink/issues)

## 首次安装

每位玩家都需要 Windows 10 或 11 x64、Steam 版初代《空洞骑士》1.5.12620 和《精灵与萤火意志》。请使用干净的《空洞骑士》游戏目录，并为独立副本预留约 10 GiB 空间。

1. 退出两款游戏。把 **OriLink-0.3.0-Windows.zip** 全部解压到 Steam 游戏库外的短英文路径，例如 `D:\OriLink`。
2. 双击 `Install.cmd`。安装器会下载并校验约 107 MB 的依赖，从本机两款游戏生成独立副本。看到绿色的 `OriLink ready` 即安装完成。
3. 登录 Steam，运行 `OriHallownest-0.9.25\Game\Play.exe`。以后也从这里启动。

**从 0.2.0 升级或沿用奥日独立版 0.9.25 的存档**　双方退出游戏，备份各自的 `Game\OriSaves`。把新包中的 `Install.cmd`、`Install.ps1` 和 `OriLink.dll` 放在原有 `OriHallownest-0.9.25` 文件夹旁，运行 `Install.cmd`，再打开原来的 `Play.exe`。

## 和朋友联机

双方安装同一版本，登录各自的 Steam 账号并互加好友。在主菜单选择 **Start Multiplayer**，填写不同昵称。

| 玩家 | 操作 |
| --- | --- |
| 房主 | 选 **Host a game**，确认 **Saves** 为 **Own files**，**Enemies** 为 **Shared**。选 **My Steam friends**，读档进入游戏。 |
| 队友 | 选 **Join a Steam friend**，点房主的名字，读自己的存档。进入同一房间即可看到对方。 |

也可以用加入码。房主在暂停菜单选择 **Copy join code**，队友选择 **Join with a code**，输入后点 **Join**。

一起开荒时，建议各选第 1 至 3 槽中的空槽。首次完整安装的第 4 槽是奥日 Mod 自带的白色宫殿体验存档。

## 合作玩法

- **战斗与猛击**　队友能看见彼此的攻击、减淡后的技能特效和猛击产生的击退与弹射。联机时打开轮盘或瞄准猛击，战斗会继续进行。
- **倒地救援**　普通战斗受到致命伤时，如果同房间还有队友且有安全落脚点，会进入 15 秒倒地倒计时。队友靠近后按住下方向或 `F1` 持续 1.5 秒，可救起队友，恢复 2 格生命并提供 2 秒保护。松开或走远会中断救援。
- **死亡规则**　超时、团灭或队友离场后正常死亡。单人、钢魂、梦境、神居、白色宫殿、斗兽场和地刺、酸液等环境伤害沿用原有规则。
- **Boss 与收集**　共同挑战假骑士时，请留在同一房间直到结算。成长模式按各自存档发放胜利奖励。护符槽、城市纹章等地面物品需要各自拾取。
- **泪水之城电梯**　房主和队友都能挥击轿厢开关和楼层呼梯开关。呼梯时请站在轿厢外，留出井道。

### 旧档缺少假骑士奖励

如果之前联机打过假骑士，且已经击败苍绿之径的大黄蜂，成长档却漏记了假骑士胜利，两人可用成长档一起回到德特茅斯。缺奖励的玩家在联机聊天框发送 `/orifk`。检测到同房间队友的胜利记录后会补记一次，收到提示后请坐长椅保存。

### 下载或启动遇到问题

请查看随包的 [安装说明与离线下载清单](README.txt)。安装日志在 `OriHallownest-0.9.25\Logs`，游戏日志在 `Game\OriLogs`。分享给朋友时请发送上面的安装包链接，安装后的目录中包含本机游戏资源、个人存档和联机配置。

0.3.0 的本机双客户端测试覆盖了泪水之城电梯、假骑士胜利结算、大黄蜂初战开场、螳螂领主触发和倒地救援。部分场景和伤害通过测试脚本触发。跨机器 Steam 联机和完整通关流程仍待更多玩家验证。

## 从源码构建

先按上面的步骤安装一次，以便从独立副本引用 Unity、游戏程序集、Modding API、OriInHallownest 和 EasyHKMP。安装 .NET SDK（构建验证使用 9.0.203），将源码克隆到单独目录。在源码根目录打开 PowerShell，按实际位置修改游戏路径。

```powershell
$game = 'D:\OriLink\OriHallownest-0.9.25\Game'
.\Build.ps1 -Game $game
.\Install.ps1 -Game $game
```

构建输出为 `out\OriLink.dll`。安装脚本优先读取脚本同目录的 `OriLink.dll`，因此请将源码和解压后的安装包分开放置。安装前请先关闭游戏。

## 依赖与致谢

OriLink 是非官方社区联机插件。安装时从上游下载固定版本组件并校验 SHA-256，游戏素材由玩家在本机提供。

| 项目 | 用途 | 上游许可 |
| --- | --- | --- |
| [yydk / OriInHallownest 0.9.25](https://github.com/yydk/OriInHallownest/releases/tag/v0.9.25) | 奥日玩法与独立安装器 | [原创代码 MIT](notices/OriInHallownest.txt) |
| [Connor-Kasper / EasyHKMP 3.0.0-easy22](https://github.com/Connor-Kasper/EasyHKMP/releases/tag/v3.0.0-easy22) | 基于 Extremelyd1 等人开发的 HKMP，提供联机与敌人同步 | [LGPL 2.1](notices/EasyHKMP.txt) |
| [Hollow Knight Modding API 78](https://github.com/hk-modding/api/releases/tag/1.5.12620-78) | 加载 Mod | [MIT](notices/API.txt) |
| [vgmstream r2168](https://github.com/vgmstream/vgmstream/releases/tag/r2168) | 音频转换 | [许可文本](notices/vgmstream.txt) |

《空洞骑士》由 Team Cherry 开发，《精灵与萤火意志》由 Moon Studios 开发。游戏名称、角色和素材归各自权利人所有。
