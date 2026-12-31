# 鸭神与压路机

弈仙牌双角色淘汰演出 MOD，使用 [Airexplosion 的 MOD SDK](https://github.com/Airexplosion/yixianpai-mod-sdk)。屠馗完成《Street Fighter III: 3rd Strike》风格的瞬狱杀；林小月完成时停、飞刀与压路机演出。

v0.1.5 适配 Steam build `27809384` 与 MOD Manager `1.1.1`，更新战斗接口和独立计算器，并加入屠馗「仙府上将」外观支持。

## 触发条件

- **屠馗 · 瞬狱杀**：在击杀并淘汰对手的同一回合，实际打出过「百杀破境掌」或「逍遥无影拳」。最后一击可以来自该回合的另一张牌、追击或回合结束效果。背后和背景显示红色书法「鸭」。
- **林小月 · 时停压路机**：同一回合中，先前已完整打出的一张牌实际攻击至少两次，并在这一次出牌中清除对手至少一层「护体」；之后「万法归灵剑」的直接攻击击杀并淘汰对手。猫影追加攻击计入攻击次数。

淘汰指对手不是心魔，并且因本次战败降至零或负命元。仅击败本轮但对手仍有命元时不会触发。普通回放、内置复盘和未结算练习输入都需要满足对应的出牌与淘汰条件。已结算记录还必须与当前游戏计算出的胜者、生命差、回合数和随机消耗一致；旧版本记录不再吻合时保留普通播放。

两套演出替换符合条件的整个回合动画，保留原战场、左右站位、原生伤害计算和伤害飘字。林小月先前的攻击对应飞刀命中，万法归灵剑对应压路机落地。结束姿势及压路机保持到离开、跳过或重新播放该场战斗。

本版核对现有服装、换色和新增屠馗资源，共十种战斗外观绑定。人物与表情仅使用游戏自带贴图；林小月没有另绘喊叫面部。音量跟随游戏音效设置。新增或修改外观时，构建会要求重新检查骨骼与动作映射。

## v0.1.5 更新

- 在 [Airexplosion 的兼容性贡献](https://github.com/sharpobject/yxp-defeat-finishers/pull/3) 基础上，适配新的出牌上下文、攻击目标、格挡入口和演出延迟。
- 更新独立战斗计算：正确初始化卡牌格位和上下文，保留当前增益管理、临时牌恢复与招式词缀规则，按实际减少量记录护体消耗，并继续拒绝缺失的随机结果。
- 屠馗「仙府上将」演出前段使用原生骨骼和贴图编排动作；结束采用完整的原生背身姿势，并保留轻微呼吸变化。切入肖像由该外观的原生战斗网格绘制，原有两行肖像像素保持不变。
- 另外十份嵌入素材与 v0.1.4 相同，包括两套声音和已修复的火焰。两套演出的总时长、触发规则和伤害时间点保持不变。
- 公开本版作者编写的计算器生成器，并检查生成源码的完整文件集合，防止游戏更新后继续编译已经删除的类型。

## 安装

1. 安装与当前游戏版本相容的 Airexplosion MOD Manager；本版面向 `1.1.1`。
2. 从本项目的 Releases 下载 MOD ZIP，在管理器中导入并启用。
3. 完成正在进行的对局后，完整退出并重新启动游戏。

卸载时在管理器中禁用或移除本 MOD，然后重新启动游戏。不要与另一个已包含这两套演出的整合 MOD 同时启用。本仓库不提供游戏、加载器安装程序或游戏引用 DLL。

## 验证

当前游戏配置上的独立计算器通过 84 项检查，覆盖两种触发条件、护体与追加攻击、复活、命元保留、练习与复盘输入、随机结果不足、记录不一致以及输入数据不被修改。公开的三项 Python 准备测试也通过，包含删除旧类型后不再将其送入编译器的回归检查。

最终 v0.1.5 DLL 为 5,923,840 字节，SHA-256 `1b0955b6f763cf42e7de159dbd35a29de51d70cbcae51d02202122b63a26e40c`。Windows 原生 API、直接引用和运行时反射禁用检查全部通过；SDK checker 为 0 错误、1,264 警告。干净源码归档重建的 DLL 字节完全相同，十一项编译后素材工厂也逐字节匹配已核对的 PNG/WAV。

发布 ZIP 为 4,796,664 字节，SHA-256 `0fb11ebd5ebfaf1e983e21461e4065211ea7af6367bec9e80145af13c5cfd7b7`，只含 manifest 和插件 DLL。

同一 DLL 在 Steam build `27809384` 的实际 Windows IL2CPP 游戏中，使用 macOS Whisky Wine 和 Manager `1.1.1` 运行时通过四项离线测试：屠馗回放、林小月回放、原生复盘，以及仅替换外观的仙府上将测试。完整演出、飞刀／压路机的实际命中时机、结束保持、重播清理、状态栏恢复和 SDK 停用均通过。测试进程全部退出；四项最终验收运行保留了玩家游戏。

已检查原生画面，取样覆盖屠馗热血、林小月睡衣和新增屠馗外观，不代表十种外观都逐一播放。新增外观使用合成外观覆盖：当前原生 catalog 缺少它的 HUD 头像，演出切入肖像与身体正常显示。本次运行是在 Wine 下执行 Windows 游戏，未覆盖 Windows 系统宿主、账号登录或管理器安装界面。音频输出静音；检查了加载、播放时钟及原始字节，没有新增听感验收。

## 开发与素材

作者编写的计算器生成器位于 `tools/calculator`。构建仍需要合法游戏副本提取的原始程序集、当前配置、共享 oracle 工具依赖和经核对的十一份素材；这些输入不随源码分发。详见 [构建说明](BUILDING.md) 和 [致谢](CREDITS.md)。公开仓库不包含私人回放、账号数据或测试日志。

## English

Two elimination cinematics for Airexplosion's Yi Xian Pai mod loader. Tu Kui performs a Third Strike–inspired Raging Demon; Lin Xiaoyue performs a time-stop, knives and steamroller sequence. Both replace the entire qualifying turn, retain the stage, equipped costume and native damage text, and hold the ending until the battle is left, skipped or replayed.

Tu Kui must actually play Realm-Killing Palms or Carefree Shadowless Fist during the eliminating turn. Lin Xiaoyue needs an earlier completed card activation in the same turn to make at least two attacks **and** clear Guard Up, followed by Dharma Spirit Sword's direct killing attack. Extra Cat Shadow attacks count. The defeated opponent must not be an inner demon and must lose their remaining Destiny. Completed records must also match the current calculation; stale results retain ordinary playback.

Version 0.1.5 targets Steam build `27809384` and MOD Manager `1.1.1`. It incorporates [Airexplosion's compatibility contribution](https://github.com/sharpobject/yxp-defeat-finishers/pull/3), updates the detached calculator, and provides ten costume/recolor bindings. Tu Kui's new 仙府上将 costume uses the native rig and textures for its front-facing choreography and a complete native rear pose with subtle breathing at the ending. Its portrait row is rendered from the native battle mesh; the previous two rows are unchanged. The other ten media files, including both audio tracks and the repaired flame, are identical to v0.1.4. Characters and faces use only original game textures.

The detached calculator passes 84 checks and all three public preparation tests pass. The final DLL passes Windows native API, direct-reference and no-runtime-reflection audits; the SDK checker reports 0 errors and 1,264 warnings. A clean source-archive rebuild produces the same DLL, and all eleven compiled media factories match the reviewed PNG/WAV bytes.

DLL: 5,923,840 bytes, SHA-256 `1b0955b6f763cf42e7de159dbd35a29de51d70cbcae51d02202122b63a26e40c`. ZIP: 4,796,664 bytes, SHA-256 `0fb11ebd5ebfaf1e983e21461e4065211ea7af6367bec9e80145af13c5cfd7b7`.

This exact DLL passed four offline runs in the actual Windows IL2CPP game under Whisky Wine with Manager 1.1.1: Tu Kui replay, Lin Xiaoyue replay, native Recap, and a synthetic Tu Kui skin2 appearance override. Complete movies, native knife/roller hit timing, held endings, replay cleanup, status restoration and SDK disable passed. All accepted test processes exited and preserved active player games. Native frames were reviewed for Tu Hot Blood, Lin Hood and the new Tu appearance; this is not a playback test of every appearance. The stock catalog lacks the synthetic skin2 HUD avatar, while its cinematic portrait and body work. These tests do not cover a Windows OS host, account login or the manager installer UI. Output was muted; audio loading, clocks and exact bytes were checked, without a new listening test.

Import the release ZIP through the mod manager, enable it, then restart after finishing any active game. Do not enable it alongside an integrated mod that already contains these finishers. See [BUILDING.md](BUILDING.md) for the public generator and required external inputs.
