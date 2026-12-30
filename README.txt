OriLink 0.3.0  |  奥日 × 空洞骑士联机版  |  Windows x64

每位玩家各自在自己的电脑上安装一次，联机时使用同一版本。

一、首次安装

1. 在 Windows 10 或 11 的 Steam 中安装初代《空洞骑士》1.5.12620 和《精灵与萤火意志》（奥日 2）。空洞骑士的 Steam 目录需为干净原版。安装盘建议预留 10 GiB。
2. 退出两款游戏。右键 ZIP 选择“全部提取”，解压到可写的本机短英文路径，例如 D:\OriLink。请把这个目录放在 Steam 游戏库外，路径总长控制在 70 个字符以内。
3. 双击解压后的 Install.cmd。首次安装会从 GitHub 下载约 107 MB 组件，检查 SHA-256，再从本机两款游戏生成独立副本。等待绿色的 OriLink ready 提示。
4. 登录 Steam，打开解压目录里的 OriHallownest-0.9.25\Game\Play.exe。看到主菜单的 Start Multiplayer 即可开始联机。以后直接运行 Play.exe。

二、和朋友一起玩

双方登录各自的 Steam 账号并互加好友。两人点击 Start Multiplayer，填写不同的昵称。

房主  选 Host a game，确认 Saves 为 Own files、Enemies 为 Shared。点 My Steam friends，选存档进入游戏。
队友  选 Join a Steam friend，点房主的名字，选择自己的存档。两人进入同一个房间后就能看到彼此。
加入码  房主也可在暂停菜单点 Copy join code，把码发给队友。队友点 Join with a code，输入后点 Join。

双方各自保存装备、能力和进度，在同一房间合打敌人和 Boss。一起开荒时各选第 1 至 3 槽中的空槽。首次完整安装的第 4 槽是奥日 Mod 自带的白宫体验存档。

三、0.3.0 联机玩法和升级

• 从 0.2.0 升级时，双方先关闭游戏，备份原 Game\OriSaves。将新包里的 Install.cmd、Install.ps1、OriLink.dll 放进原来的安装目录，和 OriHallownest-0.9.25 文件夹同级。运行 Install.cmd，继续用原来的 Play.exe 和各自的存档。
• 共同挑战假骑士时，请留在同一个房间直到结算。双方各自在成长模式下按本地规则获得胜利奖励。护符槽、城区纹章等地面物品仍需各自拾取。
• 旧档补领仅供一起打过假骑士、已击败苍绿之径的大黄蜂，但缺少假骑士胜利记录的玩家使用。两人用成长档回到德特茅斯，缺奖励的人在联机聊天框输入 /orifk 并发送。队友的存档有假骑士胜利记录时，会补记本次胜利。收到提示后坐长椅保存。重复输入只会提示已记录。
• 泪水之城的升降梯可由同房间队友挥击轿厢开关或楼层呼梯开关。呼梯时请站在轿厢外，留出井道。
• 同房间有队友时，普通战斗受到致命伤会在可落脚处倒地 15 秒。队友靠近后按住下方向键（默认 S、方向键 ↓ 或手柄摇杆向下）或 F1，持续 1.5 秒即可救起。被救者恢复 2 格生命，获得 2 秒保护。中途松开或离开范围会中断救援。
• 超时、团灭或队友离场会进入原有死亡流程。单人、钢魂、梦境、神居、白色宫殿、斗兽场以及地刺、酸液等环境伤害沿用游戏原有规则。

四、常见问题

• 已有奥日独立版 0.9.25 并希望沿用进度时，先退出游戏，备份原 Game\OriSaves。把 Install.cmd、Install.ps1 和 OriLink.dll 放到与原 OriHallownest-0.9.25 文件夹同级的位置，再运行 Install.cmd。
• 下载中断时检查 GitHub 连接，再次运行 Install.cmd。也可从下列发布页下载四个原文件，保持原名放进 Install.cmd 旁的 .downloads 文件夹，再重试。两个组件 ZIP 和联机 ZIP 均保持压缩状态。
• 安装器找不到游戏时，从 .downloads 打开奥日安装器，手动选择两款游戏目录，安装位置选 Install.cmd 所在文件夹。完成后再运行 Install.cmd。安装日志在 OriHallownest-0.9.25\Logs。
• 主菜单缺少联机按钮时，核对启动路径末尾是 Game\Play.exe。游戏日志在 Game\OriLogs。
• 转发时只发最初的 OriLink ZIP。安装后的目录包含游戏资源、个人存档和本机联机配置。

五、依赖来源

奥日 × 空洞 0.9.25（yydk，原创代码采用 MIT 许可）
https://github.com/yydk/OriInHallownest/releases/tag/v0.9.25
  OriInHallownest-0.9.25-Setup-x64.exe
  moddingapi.v78.windows.zip
  vgmstream-win64.zip

EasyHKMP 3.0.0-easy22（Connor-Kasper，基于 Extremelyd1 等人开发的 HKMP，LGPL-2.1）
https://github.com/Connor-Kasper/EasyHKMP/releases/tag/v3.0.0-easy22
  EasyHKMP-manual.zip

社区接口和音频工具的来源与许可见 notices 文件夹。安装后可在 Game\ThirdParty.txt 和 Game\hollow_knight_Data\Managed\Mods\HKMP 查阅上游组件说明。
