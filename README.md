# AlphaDefect · 杀戮尖塔 2 铁甲助手

把公开的 **AlphaDefect 铁甲模型**接到正在显示画面的《Slay the Spire 2》，在游戏内提供自动决策、暂停、单步执行和只看建议。

这是独立实现的游戏桥接 Mod 和本地推理服务，**不是作者未发布的直播 Mod**。

## 使用效果

| 操作 | 行为 |
|---|---|
| **F8** / 自动按钮 | 开启自动运行，再按一次暂停 |
| **F9** / 下一步 | 执行一次决策后停住 |
| **F10** / 暂停 | 停止后续自动动作 |
| 只看建议 | 计算建议，不操作游戏 |

每次启动默认暂停。“一步”可以是打一张牌、结束回合、选择奖励或地图节点。暂停后可以手动接管；已经开始的动作和动画会正常结算。助手不自动开始新一局。

## 当前范围

- Windows，Steam 游戏 **v0.114.0 public-beta**。
- **单人铁甲**，使用 `ironclad_ema_v24782.pt`，固定观测格式 **28**。
- 本地 CPU、FP32 推理；不需要模型 API 密钥，也不调用付费模型服务。
- 可见游戏中已验证自动出牌、首战获胜、领取金币和卡牌、选路进入下一场战斗、单步与暂停。
- 尚未完成可见游戏整局和所有特殊事件的覆盖验证；异常或不支持的界面可以暂停后手动处理。
- 权重训练于旧游戏版本；适配 v0.114.0 不等于复现论文胜率。

## 安装与启动

需要自己拥有并安装对应版本的游戏。首次部署请按 [安装说明](docs/SETUP.md) 准备上游源码、Python、.NET 和模型权重。

部署完成后，双击 **[启动铁甲助手.cmd](启动铁甲助手.cmd)**，进入铁甲单人对局，使用左侧面板或快捷键。

游戏路径可以通过 `-GameDir`、环境变量 `STS2_GAME_DIR` 或不入库的 `local.settings.json` 指定；部署脚本也会尝试查找 Steam 游戏库。

```json
{
  "game_dir": "D:/SteamLibrary/steamapps/common/Slay the Spire 2"
}
```

更多操作见 [使用说明](使用说明.txt)，技术细节和验证边界见 [DEPLOYMENT.md](DEPLOYMENT.md)。

## 仓库内容

```text
mod/AlphaDefectBridge/    游戏 Mod、真实界面动作、观测适配、控制面板
deployment/              构建、安装、启动、推理及验证脚本
deployment/patches/      上游所需的最小本地目录补丁
docs/                    首次安装说明
licenses/                上游许可与第三方说明
```

游戏 DLL、资源包、反编译代码、玩家存档、日志、模型权重、运行时和上游完整源码均留在本地，不随本仓库提交。上游源码由脚本拉取固定提交，权重从作者发布页下载并校验 SHA256。

## 来源

- [AlphaDefect 论文](https://arxiv.org/abs/2611.31076)
- [AlphaDefect-Public](https://github.com/hmty-CHEN/AlphaDefect-Public)，固定提交 `51b6ccba61d181740a040be0d76874a8f72ad544`
- [铁甲官方权重](https://github.com/hmty-CHEN/AlphaDefect-Public/releases/tag/weights-v6)
- [STS2MCP](https://github.com/Gennadiyev/STS2MCP)，真实游戏动作接口的参考

第三方许可范围见 [NOTICE.md](NOTICE.md)。本项目与 Mega Crit 及 AlphaDefect 作者无隶属关系。
