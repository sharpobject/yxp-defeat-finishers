# 致谢与素材来源

v0.1.5 适配当前游戏与管理器，并为屠馗「仙府上将」补充原生动作和肖像。角色、服装与面部仍只使用弈仙牌原有素材；另外十份嵌入素材沿用 v0.1.4。

- [Airexplosion](https://github.com/Airexplosion) 提交了 [Steam 27809384 兼容性 PR #3](https://github.com/sharpobject/yxp-defeat-finishers/pull/3)，更新出牌上下文、攻击与格挡钩子、延迟生成和集合转换。本版在该贡献基础上完成独立计算器、原生外观和完整发布构建的后续适配。
- 弈仙牌角色、服装、表情、立绘与原始骨骼来自游戏自身。本 MOD 使用角色现有骨骼编排动作，角色面部只使用游戏自带贴图。新增仙府上将肖像由其原生战斗网格和贴图绘制；原有两行肖像像素保持不变。该服装的前段动作及完整背身姿势取自游戏原生动画，并在结束保持中加入轻微呼吸变化。
- 屠馗演出参考 Capcom《Street Fighter III: 3rd Strike》豪鬼的 Raging Demon。像素特效参考 [Zweifuss 的 3rd Strike 素材档案](https://www.justnopoint.com/zweifuss/)。音效来自 GM 的 3rd Strike 豪鬼转换所保留的独立游戏音效，按原有状态声明选取并与演出事件对齐；参考关闭音乐的街机实际录音调整相对音量，并不声称与街机混音逐字节相同。
- 林小月演出参考 Capcom 的《JoJo's Bizarre Adventure》街机版 DIO 超必杀及其时停、飞刀、压路机模因。DIO 声音素材见 [The Sounds Resource 的 DIO 素材页](https://sounds.spriters-resource.com/arcade/jojosbizarreadventure/asset/402157/)，通用命中、超级闪光与重击音效来自 pomwawa 整理的[街机战斗音效](https://sounds.spriters-resource.com/arcade/jojosbizarreadventure/asset/516675/)；压路机与飞刀像素取自 [Sprite Database 的 DIO 素材表](https://spritedatabase.net/files/arcade/613/Sprite/DioBrando.png)。超级闪光依据 [街机画面参考](https://www.youtube.com/watch?v=b_g9ufxg28k) 整理。
- 火焰原图包含豪鬼身体，扣除人物后留下了人形空洞。v0.1.4 使用受原始火焰局部纹理约束的生成修复，再以原始火焰片段细化全部 30 帧；最终仍保持原生分辨率、原有颜色和修复区域以外的原始像素。v0.1.5 沿用该图集。修复图不是官方未遮挡火焰图层。
- 红色「鸭」书法图片为本项目通过图像生成工具制作，再作为透明图片用于角色背部与背景。
- 加载器接口与检查／打包工具来自 [Airexplosion/yixianpai-mod-sdk](https://github.com/Airexplosion/yixianpai-mod-sdk)。SDK 使用 MIT 许可证。本版区分公开 SDK 的便携构建工具与 MOD Manager 1.1.1 实际分发的运行时 DLL，具体输入见 [构建说明](BUILDING.md)。

本项目的演出编排、角色动作、音效时间表和独立计算器准备工具由本 MOD 作者维护；上述兼容性贡献保留其原作者归属。以上游戏素材的著作权属于各自权利方。源码仓库不包含游戏程序集、素材源压缩包或生成的媒体字节源码。
