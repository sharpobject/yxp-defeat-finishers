# 构建说明 / Building

公开源码包含加载器入口、回调式播放流程、动作和时间表、素材编码器、构建检查及打包脚本。它不包含可直接重建游戏资源的完整输入。发布构建固定编译器源码路径；从干净源码归档重建后比较 DLL 字节。

## 所需环境

- Python 3.10+ 与 UnityPy、.NET SDK 9（编译器产生 C# 7.3 / 游戏框架兼容的插件）。
- [官方 SDK](https://github.com/Airexplosion/yixianpai-mod-sdk)，便携 checker 工具使用提交 `b49e391effeba3ed96bd73cd0e1b536bb7fc7f4e`（SDK 1.0.2）。编译和运行使用官方 MOD Manager 1.1.1 安装包中的两个 SDK DLL，不能用 SDK 仓库版本代替运行 DLL 的摘要。SDK 工具需要 .NET 8 或以上；构建脚本允许使用较新的运行时。
- 独立的 YXP 开发工作区，提供当前游戏原始引用、共享 oracle 依赖、经核对的规则描述模板及十一份素材。使用自己的合法游戏副本。上述输入不随本仓库分发；本版计算器生成器的作者源码在 `tools/calculator`。

本仓库的 `tools/calculator` 包含本版作者编写的独立计算器生成器。原生提取和共享 oracle 依赖仍由开发工作区提供，不能仅凭这个公开仓库完成首次提取。`--workspace` 指向具有 `source/build.py` 和 `tools/calculator/prepare.py` 所声明依赖的 YXP 工作区，包括工作区标记、原始输入选择工具和 `OwnedAccumulatedText.cs` 中的已核对中文规则模板。

`--game-input` 指向同一 Steam build 的原始输入目录，结构为：

```text
provenance.json
windows-native.json
authored-inputs.json
authored/catalog.json
DarkSun.HotUpdate.dll
managed/*.dll
```

生成器还使用工作区相邻的 `yisim/tools/game_oracle_builder` 中四份作者工具：`SeededChoicesRewriter.cs`、`strip_policy.json`、`seeded_rng_sites.json` 和 `OracleChoices.cs.txt`。这些依赖仍须另外提供。还需要 ilspycmd `9.1.0.7988` 的反编译程序集；位置由构建项目的 `DecompilerRoot` 指定。生成的游戏计算代码保存在被忽略的 `generated/native`，不得提交。

通过 `--assets` 显式提供本版十一份 PNG/WAV，`source/emit_media.py` 会逐项核对摘要。v0.1.5 仅扩充屠馗肖像 PNG，另外十份素材与 v0.1.4 一致。火焰图集仍为 1740 × 1325 像素，按 6 列 × 5 行存放 30 个 290 × 265 原生帧；音轨仍为单声道 16 位、22050 Hz PCM，屠馗 149940 个采样（6.8 秒），林小月 244755 个采样（11.1 秒）。

```sh
python3 source/build.py --workspace "$YXP_WORKSPACE" --sdk "$YXP_SDK" \
  --game-input "$YXP_GAME_INPUT" --windows-native "$YXP_WINDOWS_NATIVE" \
  --bundles "$YXP_FINISHER_BUNDLES" --assets "$YXP_FINISHER_ASSETS"
```

默认输入由工作区 `targets.json` 的 `retail` 项选择，构建会通过 `target_config.py` 校验原始输入及 HotUpdate 摘要。先用工作区维护的提取流程准备当前游戏，再运行此命令。v0.1.5 针对 Steam build `27809384`；发布前必须为最终 DLL 保留本次静态检查和相应客户端的验证结果。

`YXP_SDK` 需含 `sdk/net40` 和 `tools/yx-patch.dll`。本次使用 Manager 1.1.1 的运行时 DLL 作为 `sdk/net40`，以及上述公开 SDK 的便携 checker 作为 `tools`；Manager 自带的 Windows 自包含工具不能直接通过 macOS dotnet 执行。`YXP_FINISHER_ASSETS` 指向本版哈希校验的十一份 PNG/WAV；新版屠馗肖像图集新增仙府上将行，768 × 768，原有两行像素不变。`YXP_FINISHER_BUNDLES` 指向与输入 catalog 匹配的完整原生 AssetBundle 目录；构建只读该目录，检查当前配置的全部十种外观与 Spine 字节摘要。仅有 HotUpdate/config 的精简提取目录不够。可用 `--game-input` 指定具有上述完整文件布局的另一个已提取游戏输入目录；不同游戏版本需要重新生成计算器并验证布局和动作绑定。

构建输出是 `mod/manifest.json` 和 `mod/plugins/YxpDefeatFinishers.dll`。音频和图片按原始编码嵌入插件，通过直接字节数组读取，不依赖运行时查找资源路径。构建只在私有编译引用中公开必要的类型、字段和方法。最终插件直接访问原生成员，该引用副本不会进入 MOD。

构建在复制最终插件前执行直接方法／字段引用检查、运行时反射禁用检查、Windows 原生 API 检查及官方 SDK checker。`build-proof/build.json` 记录选中的游戏输入、Steam build、原始输入 provenance、Windows 输入清单和两个 SDK DLL 的摘要。Windows 检查不执行游戏路径：它读取最终 DLL 的调用、字段和类型引用，与实际 Windows 播放器的声明及原生方法表比较，包括泛型实例。编译用的 Mac Mono 引用或 SDK checker 通过不能代替这项检查。

### Steam 27809384 源码适配

[Airexplosion 的 PR #3](https://github.com/sharpobject/yxp-defeat-finishers/pull/3) 提供本版钩子、延迟及集合转换适配的基础。播放器沿用游戏传入的 `CardExecutionContext`，把攻击的实际目标单独传给伤害计算。编译引用工具核对出牌、效果、攻击与格挡的方法类型，并在 `reference.json` 记录对编译器开放的成员。

独立计算器同步当前游戏的 `BattleBuffManager`、临时牌恢复和招式词缀规则。初始卡牌写入实际 `cardInfo.index` 和完整 `CardItemContext`；护体条件读取 `ApplyDelta` 返回的实际变化量。仅供原生 UI 图标使用、在独立计算中没有订阅者的增益通知事件会被删除，实际增益读写保留。即使原生游戏在回放中抑制随机结果缺失的错误日志，独立计算仍会拒绝这种输入。生成缓存核对 `.cs` 文件的完整集合，降低语言版本时也删除已不在当前输入中的旧类型。

Manager 1.1.1 的钩子按方法名和参数个数绑定。`PlayAnimation` 有两个三参数重载，演出改在胜者的格挡入口处理。延迟生成器用 SDK 改写器逐组验证候选常量，跳过与战斗数据共用数值的位置。完整运行 `delay-audit`（省略 `generate-only`）还会检查这版游戏中 3 组已知冲突。最终插件继续接受本页的原生 API、外观和客户端检查。

公开源码中的计算器转换测试可在仓库根目录单独运行。

```sh
python3 -m unittest discover -s tests
```

### Windows 原生检查输入

默认使用所选游戏输入目录内的 `windows-native.json`；可用 `--windows-native "$YXP_WINDOWS_NATIVE_MANIFEST"` 指定另一份清单。清单缺失、Steam build 不匹配或 HotUpdate 摘要与所选游戏不同都会阻止构建，不会退回上一版本的 Windows 输入。

清单记录以下字段。路径使用开发机上的绝对路径，全部输入保持私有，不随源码或 MOD 发布：

| 字段 | 内容 |
| --- | --- |
| `steam_build_id` | 与所选游戏 provenance 相同的 Steam build |
| `game_assembly` | 实际 Windows `GameAssembly.dll` 的 `path` 与 `sha256` |
| `global_metadata` | 同一 Windows 发行版 `global-metadata.dat` 的 `path` 与 `sha256` |
| `hot_update` | 同版原始 `DarkSun.HotUpdate.dll` 的 `path` 与 `sha256` |
| `dummy_dll_directory` | 从上述原生文件提取的完整声明 DLL 目录 |
| `dummy_dll_sha256` | 该目录每个 DLL 文件名及其 SHA-256 |
| `script` | 同次提取的完整 `script.json` 的 `path` 与 `sha256` |
| `provenance` | Steam depot/manifest、HotUpdate 提取和原生元数据提取的来源收据 |

先从合法取得的当前 Windows 游戏副本提取声明与原生方法表；保存工具版本、实际命令、源文件摘要及输出摘要。准备清单时核对官方 depot 的文件摘要，确保 `GameAssembly.dll`、元数据、HotUpdate 和提取结果来自同一版本。检查器重新核对清单中所有原生输入文件的字节，要求声明目录没有未绑定的 DLL，并记录实际解析到的 HotUpdate 与 SDK DLL 摘要。更新游戏后必须准备与新输入匹配的清单，不能只修改旧清单里的版本号。

`build-proof/runtime-audit.json` 中的 `windows_native.pass` 必须为 `true`，缺失声明、原生方法或泛型实例均为构建错误。这项静态检查负责 API 覆盖；画面、声音、演出时机与游戏行为仍需在相应客户端中验证。

## 当前实现与验证边界

v0.1.5 的外观检查覆盖当前十种服装／换色绑定。新增屠馗仙府上将的前段演出使用原生骨骼和贴图编排动作；背身结束采用完整原生姿势并保留轻微呼吸。其肖像由原生战斗网格和贴图绘制，追加为 768 × 768 肖像图集的第三行，前两行像素保持不变。另十份嵌入素材不变；人物与表情仍只使用原生贴图，两套演出总时长和伤害时间点不变。

独立计算器在当前配置上通过 84 项检查，包括触发条件、实际护体消耗、追加攻击、复活／剩余命元、练习／复盘、随机不足和输入不变性。过时的已结算记录必须拒绝选择演出；一个由当前原生游戏独立确认结果的输入副本能正常选择演出。公开的三项 Python 准备测试检查集合转换和已删除类型不再进入编译器。

这些检查不代替最终 DLL 的运行验证。Windows 原生 API 审计检查方法、字段、类型和具体泛型实例；接口／抽象方法的虚调用只证明保留了分派声明。最终 DLL 仍须通过 SDK checker、直接引用和运行时反射禁用检查。十种外观的静态绑定检查不代表本次逐一播放过全部外观。

复盘的已结算输入可能保留战前命元。计算器校验原始战斗结果后，在独立状态上调用原生命元扣除逻辑取得最终命元。播放器保留 `CardActionBase.Execute` 的原生结果任务，只在非泛型 `ExecuteEffect` 前等待演出，不增加 Windows 未保留的泛型 completion source。需要调整旧服装膝部时，继续调用已保留的原生 `IkConstraintTimeline`。

发布时按 `FinisherMedia` 的十一项命名方法读取最终插件的编译后 RVA 字节，逐一比对 PNG/WAV 的长度、SHA-256 及完整字节。仅有素材源码摘要不足以证明最终 DLL 的内容；检查在构建工具中完成，游戏内只调用直接字节数组工厂。

最终 DLL／ZIP 摘要及当前游戏运行结果由 README 的发布验证记录提供。实际 Windows 可执行文件在 Wine 下运行，应明确区分于 Windows 系统宿主；保存输入调用原生战斗接口的测试，也应区分于账号登录和管理器安装界面的端到端测试。音频加载／播放时钟和媒体字节检查不等同于录音或听感检查。不得将历史版本的通过结果用于本版声明。

## 打包

原生测试完成后，使用明确的构建收据打包：

```sh
python3 tools/pack_release.py --mod mod --sdk "$YXP_SDK" \
  --audit build-proof/runtime-audit.json --out dist
```

脚本只接受 manifest 和单一插件 DLL，先核对已审计 DLL 的摘要并要求 `windows_native.pass == true`，再调用官方 `yx-patch pack`（不跳过检查），最后确认 ZIP 恰好只有这两个文件。不会包含游戏引用、生成源码、私人回放、测试日志或素材源档。

The public repository contains authored implementation and preparation tools. Building still requires the documented native-input/shared-oracle workspace and exact media inputs; this is not a self-contained game-source distribution. The build does not install or launch the game. Packaging creates a local ZIP and performs no upload.
