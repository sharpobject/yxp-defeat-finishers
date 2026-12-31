# 鸭神与压路机

弈仙牌双角色淘汰演出 MOD，使用 [Airexplosion 的 MOD SDK](https://github.com/Airexplosion/yixianpai-mod-sdk)。屠馗完成《Street Fighter III: 3rd Strike》风格的瞬狱杀；林小月完成时停、飞刀与压路机演出。

v0.1.5 适配 Steam build `27809384` 与 MOD Manager `1.1.1`，更新战斗接口和独立计算器，并加入屠馗「仙府上将」外观支持。

## 触发条件

- **屠馗 · 瞬狱杀**：在击杀并淘汰对手的同一回合，实际打出过「百杀破境掌」或「逍遥无影拳」。最后一击可以来自该回合的另一张牌、追击或回合结束效果。背后和背景显示红色书法「鸭」。
- **林小月 · 时停压路机**：同一回合中，先前已完整打出的一张牌实际攻击至少两次，并在这一次出牌中清除对手至少一层「护体」；之后「万法归灵剑」的直接攻击击杀并淘汰对手。猫影追加攻击计入攻击次数。

淘汰指对手不是心魔，并且因本次战败降至零或负命元。仅击败本轮但对手仍有命元时不会触发。普通回放、内置复盘和未结算练习输入都需要满足对应的出牌与淘汰条件。已结算记录还必须与当前游戏计算出的胜者、生命差、回合数和随机消耗一致；旧版本记录不再吻合时保留普通播放。

两套演出替换符合条件的整个回合动画，保留原战场、左右站位、原生伤害计算和伤害飘字。林小月先前的攻击对应飞刀命中，万法归灵剑对应压路机落地。结束姿势及压路机保持到离开、跳过或重新播放该场战斗。

本版包含屠馗三套服装、林小月三套服装及相应换色，共十种外观绑定。人物与表情仅使用游戏自带贴图；林小月没有另绘喊叫面部。音量跟随游戏音效设置。新增或修改外观时，构建会要求重新检查骨骼与动作映射。

## v0.1.5 更新

- 在 [Airexplosion 的兼容性贡献](https://github.com/sharpobject/yxp-defeat-finishers/pull/3) 基础上，适配新的出牌上下文、攻击目标、格挡入口和演出延迟。
- 更新独立战斗计算：正确初始化卡牌格位和上下文，保留当前增益管理、临时牌恢复与招式词缀规则，按实际减少量记录护体消耗，并继续拒绝缺失的随机结果。
- 屠馗「仙府上将」演出前段采用游戏原生动作；结束采用完整的原生背身姿势，并保留轻微呼吸变化。切入肖像由该外观的原生战斗网格绘制，原有两行肖像像素保持不变。
- 另外十份嵌入素材与 v0.1.4 相同，包括两套声音和已修复的火焰。两套演出的总时长、触发规则和伤害时间点保持不变。
- 公开本版作者编写的计算器生成器，并检查生成源码的完整文件集合，防止游戏更新后继续编译已经删除的类型。

## 安装

1. 安装与当前游戏版本相容的 Airexplosion MOD Manager；本版面向 `1.1.1`。
2. 从本项目的 Releases 下载 MOD ZIP，在管理器中导入并启用。
3. 完成正在进行的对局后，完整退出并重新启动游戏。

卸载时在管理器中禁用或移除本 MOD，然后重新启动游戏。不要与另一个已包含这两套演出的整合 MOD 同时启用。本仓库不提供游戏、加载器安装程序或游戏引用 DLL。

## 验证

当前游戏配置上的独立计算器通过 84 项检查，覆盖两种触发条件、护体与追加攻击、复活、命元保留、练习与复盘输入、随机结果不足、记录不一致以及输入数据不被修改。公开的三项 Python 准备测试也通过，包含删除旧类型后不再将其送入编译器的回归检查。

这些计算与源码检查不等于最终 Windows 演出验收。发布构建仍须对最终 DLL 执行 Windows 原生 API、直接引用、运行时反射禁用和 SDK 检查，并在相应游戏中验证播放。旧版本的运行记录不能替代本版验证；全部外观的静态绑定检查也不代表逐一运行过全部外观。

## 开发与素材

作者编写的计算器生成器位于 `tools/calculator`。构建仍需要合法游戏副本提取的原始程序集、当前配置、共享 oracle 工具依赖和经核对的十一份素材；这些输入不随源码分发。详见 [构建说明](BUILDING.md) 和 [致谢](CREDITS.md)。公开仓库不包含私人回放、账号数据或测试日志。

## English

Two elimination cinematics for Airexplosion's Yi Xian Pai mod loader. Tu Kui performs a Third Strike–inspired Raging Demon; Lin Xiaoyue performs a time-stop, knives and steamroller sequence. Both replace the entire qualifying turn, retain the stage, equipped costume and native damage text, and hold the ending until the battle is left, skipped or replayed.

Tu Kui must actually play Realm-Killing Palms or Carefree Shadowless Fist during the eliminating turn. Lin Xiaoyue needs an earlier completed card activation in the same turn to make at least two attacks **and** clear Guard Up, followed by Dharma Spirit Sword's direct killing attack. Extra Cat Shadow attacks count. The defeated opponent must not be an inner demon and must lose their remaining Destiny. Completed records must also match the current calculation; stale results retain ordinary playback.

Version 0.1.5 targets Steam build `27809384` and MOD Manager `1.1.1`. It incorporates [Airexplosion's compatibility contribution](https://github.com/sharpobject/yxp-defeat-finishers/pull/3), updates the detached calculator, and provides ten costume/recolor bindings. Tu Kui's new 仙府上将 costume uses native actions during the front-facing phases and a complete native rear pose with subtle breathing at the ending. Its portrait row is rendered from the native battle mesh; the previous two rows are unchanged. The other ten media files, including both audio tracks and the repaired flame, are identical to v0.1.4. Characters and faces use only original game textures.

The current detached calculator passes 84 checks; all three public preparation tests pass. These results do not establish final Windows animation acceptance. Final DLL audits and current-game playback must be reported separately; historical runs and static costume checks do not establish that every costume was played in this release.

Import the release ZIP through the mod manager, enable it, then restart after finishing any active game. Do not enable it alongside an integrated mod that already contains these finishers. See [BUILDING.md](BUILDING.md) for the public generator and required external inputs.
