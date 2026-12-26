# MiyakoCarryService / 宫子护航店

## 低优先级

- **等待一个刷不出任务的Mod列表和存档**

## IDEA

- 内部调试增加载入沙盒地图功能并支持无订单生成测试用护航（服务端随机生成全新一次性护航存档）
- 视情况重新实现护航投掷手雷
- DEBUG指令菜单的生成AI再附带次级菜单，可选1~7人，选择后对指向位置的坐标从第二人开始随机偏移一些的位置0.5s间隔进行生成
- 重新实现护航卡脚时跳跃
- 增加TTS(文字转语音)适配
- 插件：护航全队/个人指令新增：魔法子弹清图、全距离吸取目标战利品、直接传送至目的地以完成指令（如瞬移前往指定地点、瞬移至需要代理完成的任务、固定武器等）、支持扩大小队阵容至13人，配置项放入X类别
- 尝试实现指令菜单下的指令快捷键绑定，属于Command分类
- 玩家与护航同步扔雷
- 个人新增代理整理战利品指令：将护航周围5米的无主战利品以最高价值、尽可能嵌套的方式进行收集（难点在于需要打破当前的单一目标战利品锁定机制，还有对套包算法的开发）
- 个人新增召唤增援指令：所有类型护航都可长按结束后花费可配置的卢布在战局中召唤好友位中的闲置护航，Boss类型护航还额外增加免费召唤3位小弟的选项，且整个过程复用邪教徒仪式的召唤圈资源和天气事件（难点在于需要适配4人以上的护航，以及需要实现全新的万圣节事件控制器，还要适配Fika）

## 切换回官方 BigBrain（3 步）

1. Client.csproj 取消注释 BigBrain 引用；
2. 全库替换 MiyakoCarryService.Client.SmallBrain → DrakiaXYZ.BigBrain（41 处 using + LayerUtils 反射字符串）；
3. Client.cs 删/注释 SmallBrainBootstrap.Initialize();，取消注释 [BepInDependency]（Fika 同理），之后可删除或 <Compile Remove="SmallBrain\**" /> 排除该文件夹。

## 已知问题

- 似乎AttackMoving总是在战斗结束后被触发
- **订单任务刷不出来**
- 认为是EFT的Bug: 可能出现敌人仇恨永远保留。明明看不见敌人，但是却会不停刷新目击敌人时间，导致无法遗忘敌人
- 在战局中重载脚本后，下一次进入战局似乎就会导致高亮Shader空引用和障碍物设置错误
- 当前的护航因为生成的口袋容器不同，会导致不同口袋的装备套装之间无法应用（不打算解决）
- 宫子若作为商人与玩家聊天，会留下商人类型的聊天记录，当移除Mcs后就会导致EFT进行商人聊天类型分支的代码随后报错。只要还使用商人类型的消息，这个问题就无法解决
- 反馈1:我在使用SPT4.1.3的护航仓库界面时非常卡，具体为仓库内拖动物品超过自身那一格都会有明显卡顿，但是拖动已经穿戴的装备以及弹挂和背包内的物品时不会有卡顿
- 反馈2:我在使用SPT4.1.3的护航时，他们进入房间加载的非常慢，具体为如果点了多个护航，那么每个护航进入房间时造成短暂的游戏未响应
- 反馈3:联机第二第三局时双方都50%且自己都作为主机，都显示了护航进队和载入信息，但是战局中没有能够生成
- **5.0下，某些护航的藏身处是无法进入的**
- 5.0 下，即便组了护航小队，但只要我调整了战局设置，在匹配界面都会显示是本地战局，而不会显示护航的模型，也没有槽位，右侧也没有队伍信息

## TODO

- 检查库存模式下是否可以正常~~使用商人和装备预设~~、藏身处设施（特殊的Bot类型无法进入，普通Pmc类型可以进入）
- **对于基准测试，所有的单项测试进行完成后，这只能检验单个行为是否在正常执行。但是最终需要进行一次更全面、更综合的测验，也就是需要测试 McsBrainLayer 等所有分支是否能够在设定好的情景下正常触发，这才是基准测试最重要的目的，即无论如何开发，都能保证我设定的决策评判McsBrainLayer逻辑不会出现偏差，比如我在生产环境中设定，在这个 if 判断下它会进行这些操作和那些操作，我就在基准测试中营造出这么一个条件，然后观察它是否真的做了这些操作和那些操作。因此，我不管你用什么办法，你必须能够在基准测试的环境下，使用或复刻一个生产环境中的 mcsbrainlayer。随后，针对 GetNextAction 函数中的每一个 return（不包括捕获异常的 return），你都要：1. 为每一个 return 的 action 设置一个满足条件进入该 action 的环境；2. 逐个测试是否能够正常进入该 action；3. 观测护航是否在进入该 action 后执行了对应的操作。4. Action内部也有不同的分化执行结果，这也要纳入测试； 5. 每一每个环节依旧保持单项独立**
- 无头下会出现此错误
```
[Error :MiyakoCarryService] [GameWorld.EFT.GameWorld::OnGameStarted() -> OnGameStartedPatch.Postfix() -> MiyakoCarryService.Client.Mgrs.EventMgr.Notify()]
事件处理错误 [GameWorldStartedEvent]: System.ArgumentException: You can only call GUI functions from inside OnGUI.
	at UnityEngine.GUIUtility.CheckOnGUI () [0x00010] in <a57394a9d85d4ac682bd3adc3d66949e>:0
	at UnityEngine.GUI.get_skin () [0x00001] in <a57394a9d85d4ac682bd3adc3d66949e>:0
	at MiyakoCarryService.Client.Utils.Draw.CreateGuiStyle () [0x00000] in <73d82f84764c43bf8f31b59d60f0fe6e>:0
	at MiyakoCarryService.Client.Mgrs.PlayerDataMgr.OnRaidStarted () [0x00086] in <73d82f84764c43bf8f31b59d60f0fe6e>:0
	at MiyakoCarryService.Client.Mgrs.BaseMgr.OnGameWorldStarted (MiyakoCarryService.Client.Events.GameWorldStartedEvent event) [0x00000] in <73d82f84764c43bf8f31b59d60f0fe6e>:0
	at MiyakoCarryService.Client.Mgrs.DataMgr.OnGameWorldStarted (MiyakoCarryService.Client.Events.GameWorldStartedEvent event) [0x00000] in <73d82f84764c43bf8f31b59d60f0fe6e>:0
	at MiyakoCarryService.Client.Mgrs.EventMgr.Notify[T] (T event) [0x0002b] in <73d82f84764c43bf8f31b59d60f0fe6e>:0
```
