# Windows 本地部署

本项目连接**可见的《Slay the Spire 2》游戏窗口**与六个角色各自的本地 AlphaDefect 模型。当前适配游戏 **v0.114.0 public-beta / build 26909018**，仅限单人对局，使用 CPU、FP32。服务按当前角色选择权重及观测格式；更换游戏版本后需要重新检查兼容性。

仓库只保存桥接代码、部署脚本和补丁。上游源码、模型权重、Python 环境、.NET SDK、游戏文件及本地日志均在首次部署时准备，不随本仓库发布。

## 1. 准备环境

- Windows x64、Git、Steam，以及你自己的游戏安装。
- Python 3.12；也可用 [uv](https://docs.astral.sh/uv/) 准备独立环境。
- [.NET 9 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0)，不能只安装 .NET Runtime。部署脚本优先使用 `runtime/dotnet/dotnet.exe`，否则使用 PATH 中的 `dotnet`。

已测试版本见 [`deployment/runtime-manifest.json`](../deployment/runtime-manifest.json)：Python 3.12.15、.NET SDK 9.0.321、PyTorch 2.15.0+cpu、NumPy 2.5.4。无需 CUDA 或付费模型 API。

以下命令均在克隆本仓库后的根目录执行。PowerShell 若阻止脚本执行，可针对单次运行使用 `powershell -NoProfile -ExecutionPolicy Bypass -File .\deployment\fetch_upstream.ps1`，不需要修改系统执行策略。

## 2. 获取固定版本的上游源码

```powershell
.\deployment\fetch_upstream.ps1
```

脚本获取 [AlphaDefect-Public](https://github.com/hmty-CHEN/AlphaDefect-Public) 的固定提交 `51b6ccba61d181740a040be0d76874a8f72ad544`，放在根目录 `AlphaDefect-Public/`，并应用 [`virtualfs-user-dir.patch`](../deployment/patches/virtualfs-user-dir.patch)。该补丁只让无界面验证引擎通过 `STS2_USER_DIR` 使用独立的数据目录。

Windows 不能创建上游某个历史训练文件中的冒号文件名。脚本使用 `--no-checkout` 和稀疏检出排除历史数据目录；不要直接替换为普通 `git clone`。本项目使用上游的 `game-v0.114.0/` 代码。

脚本可重复运行；已有检出必须处于固定提交，且只能有这份补丁的精确改动。遇到其他改动、暂存文件或未跟踪文件时会停止，不会 reset、覆盖或清理已有工作。

## 3. 创建 Python 环境

已安装并注册 Python 3.12 时：

```powershell
py -3.12 -m venv .venv
```

或者使用 uv：

```powershell
uv venv --python 3.12 --seed .venv
```

然后安装固定依赖：

```powershell
.\.venv\Scripts\python.exe -m pip install -r .\deployment\requirements-lock.txt --extra-index-url https://download.pytorch.org/whl/cpu
.\.venv\Scripts\python.exe -c "import torch, numpy; print(torch.__version__, numpy.__version__)"
```

模型服务固定使用 `.venv/Scripts/python.exe`，无需激活环境。

## 4. 下载六角色权重并核对校验值

运行统一下载器，获取六份正式发布的角色模型（合计约 470 MB），无需教师模型池：

```powershell
.\.venv\Scripts\python.exe .\deployment\download_models.py
# 只验证已有文件，不下载：
.\.venv\Scripts\python.exe .\deployment\download_models.py --verify
```

下载来源、文件大小及 SHA-256 均登记在 [`character_models.json`](../deployment/character_models.json)，对应固定上游提交的官方模型清单。下载器可重复运行，会验证已有文件；遇到校验不符的文件会停止，不直接覆盖。

| 角色 | 权重文件 | 观测格式 |
|---|---|---:|
| 铁甲战士 | `ironclad_ema_v24782.pt` | 28 |
| 静默猎手 | `silent_ema_v26428.pt` | 23 |
| 故障机器人 | `student_e_v165018.pt` | 19 |
| 储君 | `regent_student_e8.pt` | 20 |
| 亡灵契约师 | `necrobinder_raw_v25875.pt` | 28 |
| 愚者 | `fool_ema_v24181.pt` | 27 |

模型服务启动时校验全部已安装权重，启动器要求六份均校验通过。内存中只保留当前角色的一份模型；切换角色时重新加载，避免不同模型的全局输入配置相互影响。默认预加载铁甲。输入格式必须跟随登记表，不能改用上游当前默认值，例如铁甲默认格式 29。

这些权重在 v0.111.0 或 v0.113.1 训练，v0.114.0 使用上游兼容编码；不保证复现论文旧游戏版本的胜率。

## 5. 配置游戏路径

脚本会尝试从 Steam 注册表和游戏库配置中查找游戏。不能自动找到时，在仓库根目录创建被 Git 忽略的 `local.settings.json`：

```json
{
  "game_dir": "C:/Program Files (x86)/Steam/steamapps/common/Slay the Spire 2"
}
```

填写含有 `SlayTheSpire2.exe`、`release_info.json` 的**游戏根目录**，不要填写 `data_sts2_windows_x86_64` 子目录。也可给每条部署命令传 `-GameDir '你的游戏路径'`。

路径优先级：命令参数 `-GameDir` → 环境变量 `STS2_GAME_DIR` → `local.settings.json` → Steam 自动查找。配置文件中的相对路径按仓库根目录解释。

## 6. 编译、安装、启动

先关闭游戏，再运行：

```powershell
.\deployment\build.ps1
.\deployment\install.ps1
.\deployment\start.ps1
```

`build.ps1` 从你安装的游戏中引用程序集，产物在 `dist/AlphaDefectBridge/`。`install.ps1` 检查游戏版本，并复制该模组到游戏的 `mods/AlphaDefectBridge/`。`start.ps1` 在后台启动本地 Python 服务，然后通过 Steam 打开可见游戏窗口。

如需显式指定游戏路径，三条命令均支持：

```powershell
.\deployment\build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Slay the Spire 2'
.\deployment\install.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Slay the Spire 2'
.\deployment\start.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Slay the Spire 2'
```

只启动模型服务、不打开游戏可使用 `start.ps1 -NoGame`。已运行的游戏需要重启才能载入更新后的 DLL。

安装完成后可直接双击根目录的 **“启动游戏助手.cmd”**；旧的“启动铁甲助手.cmd”作为兼容入口保留，同样支持六角色。升级本地推理服务后，应先结束旧版服务，再使用启动器启动新版；健康检查不匹配时不要并行启动多个占用相同端口的服务。

## 7. 在游戏中使用

首次加载 Mod 时，到游戏的“设置 → 游戏设置 → 模组设置”中启用 **AlphaDefect 助手（AlphaDefectBridge）**，按游戏提示确认并重启。首次验证建议只启用这个助手，避免其他改变规则或卡牌的 Mod 影响输入。游戏会使用自己的 modded 存档区域。

进入上述六个角色之一的单人对局后，助手会识别当前角色并选择对应权重。使用画面中的控制面板或快捷键：

| 控制 | 行为 |
|---|---|
| F8 | 自动运行／暂停 |
| F9 | 执行一个决策，然后暂停 |
| F10 | 暂停后续自动操作 |
| 面板“建议” | 只计算推荐动作，不执行 |

启动时默认暂停。“下一步”可能是出一张牌、选择奖励、路线，或必要的界面确认；它不是自动打完整个回合。暂停不会撤回已经提交、正在结算的游戏动作。你可以暂停后自行操作，桥接层会重新读取局面。

首次运行先在新的一局验证建议和单步，再启用自动模式。游戏升级后，部署脚本会提示版本不匹配，需先检查对应 API 与观测编码。

## 检查与故障定位

```powershell
Invoke-RestMethod http://127.0.0.1:18740/health
```

应显示 `service=alphadefect-policy`、`protocol_version=2`、`ready=true`、`all_models_verified=true`、`device=cpu`、`precision=fp32`。`supported_characters` 与 `available_characters` 应各含六个角色；`models` 列出各权重及校验结果。`current_character`、`model`、`obs_format` 表示当前加载的角色，随实际请求切换，并非固定为铁甲。

模型日志位于 `logs/policy.log` 和 `logs/policy-stderr.log`；游戏连接日志位于游戏安装目录的 `mods/AlphaDefectBridge/bridge.log`。缺少模型或校验失败时，先运行 `download_models.py --verify` 排查，不要修改登记表中的校验值来跳过检查。

游戏有面板但无法决策时先检查模型服务；没有面板时检查 Mod 安装目录、游戏版本及游戏日志。画面变化期间会等待动画完成；不支持的局面或操作失败会暂停，不继续提交旧动作。

六角色模型服务已用真实无头游戏帧验证开局、地图和战斗输入，并与独立前向推理逐动作比对；角色来回切换也已验证。这不等于六角色所有可见界面、稀有事件或完整通关均已验证，遇到暂不支持的界面可暂停并手动处理。

## 来源与发布范围

- AlphaDefect 的模型、编码器及其项目代码许可见下载后的 [`AlphaDefect-Public/LICENSE`](https://github.com/hmty-CHEN/AlphaDefect-Public/blob/51b6ccba61d181740a040be0d76874a8f72ad544/LICENSE)。
- 游戏派生词表和内容目录等第三方材料的范围见上游 [`NOTICE.md`](https://github.com/hmty-CHEN/AlphaDefect-Public/blob/51b6ccba61d181740a040be0d76874a8f72ad544/NOTICE.md)，不应笼统视为 MIT 游戏素材。
- 实机动作参考来源见 [`THIRD_PARTY_NOTICE.txt`](../mod/AlphaDefectBridge/Actions/THIRD_PARTY_NOTICE.txt)。
- 游戏程序集、资源、存档、反编译文件、本地绝对路径配置、模型文件和运行日志不应提交或上传。本项目需要用户自己的合法游戏安装。
