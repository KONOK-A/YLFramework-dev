# YLFramework 代码规范

适用于 YLFramework 自有代码。准确、清晰优先；第三方实现和协议字段保持其规则。分层与依赖方向见 [架构](Architecture.md)。

## 命名

协议和序列化规则优先于访问级别；`public` 不等于可序列化。

| 对象 | 规则 |
|---|---|
| 类型、方法、属性、事件、枚举及成员 | PascalCase；接口 `IResourceSource`，泛型参数 `TState/TKey` |
| const（含私有、局部常量） | PascalCase，优先于其他字段/局部变量规则 |
| 参数、普通局部变量 | camelCase |
| 实际 Unity 序列化字段 | camelCase，优先于访问级别规则 |
| private 非 Unity 序列化字段（非 const） | `_camelCase`，static/readonly 同规则 |
| 其他非 Unity 序列化数据成员 | PascalCase |

- 缩写用 `Id/Http/Json/Xml/Url/Api/Guid/Mvid/Fsm`；保留 UI、IO、官方产品名和外部契约。
- 文件名对应主类型，partial 用 `Type.Concern.cs`；集合用复数，歧义数值注明单位，如 `timeoutSeconds`。
- 异步入口用 `Async`；事件表达已发生的事，如 `Completed`；Unity 消息/覆写钩子可用 `OnXxx`，处理器可用 `HandleXxx`。
- 名称优先说清角色。例如排序前待校验的序号可用 `proposedSequence`，避免让读者把它当成已提交值。区分行号与索引、借用与持有、请求与结果。
- 保留短循环变量、公式惯用符号和含义清楚的 Manager、Helper 等名称。

## bool

- 状态、持有、能力用 `Is/Has/Can`；策略、支持、要求可用 `Should/Supports/Requires`。按成员规则写成 `_isReady`、`isReady` 等。
- `loop/fade/bindCore/includeInactive` 是行为选项，不机械加 Is；`Contains/Matches/Exists/TryGetValue` 不重复加判断前缀。
- 普通 bool 直接判断；保留 bool? 的 null 语义、原真值和默认值，不为正向命名反转行为。

## 从调用处检查可读性

从一个实际调用开始读。读者应能判断要传什么、正常情况下会做什么、失败或退出时谁负责收尾。下列取舍以具体代码为准，允许为理解和维护增减行数。

- **调用意图**　多个独立选项容易混淆时用具名实参。互斥的模式适合用枚举。例如查询焦点窗口时，`Query(root, PanelQuery.Focused)` 直接说明了要找哪个窗口。数字代表阶段或特殊用途时给它一个名字。先理清实参的含义，再判断是否需要组合成新类型。
- **分支顺序**　简单二选一可以用三元表达式。多种状态按优先级展开，让每个条件与对应结果相邻。尽量把会写入、取消或释放的操作放在看得见的位置，保留短路、求值和异常处理顺序。
- **方法边界**　让入口展示主要步骤。能独立命名且有明确结果的步骤可以提取。只多一次跳转的私有转发可内联。简短的借用、接管和增持入口表达了不同的归还责任，应保留这种区别。
- **回调与清理**　可以合并重复的判断规则，但要保留每次检查的时机。例如 HTTP 读取 `handler.text` 和 `handler.data` 时，自定义处理器都可能同步取消请求。两次读取后分别复核，才能避免发布失效结果。让清理逻辑靠近所取得的资源，保留异常发生时的释放顺序和原始错误。
- **注释**　用中文说明代码难以直接表达的约束、算法依据与所有权。实现变化时同步相关注释和 XML，保留版权。能用清晰名称说明的动作无需逐行复述。

## 排版与组织

- C# 9、UTF-8 无 BOM、LF、四空格、单 EOF 换行、无行尾空白；block namespace、Allman 大括号。
- 控制块展开，一行一语句、一字段一声明；多步 setter、状态 lambda 和异常收尾展开并正确缩进。简单属性/转发可用表达式体。
- 120 列软上限，续行缩进四空格；不为行宽改字符串或 URL。System using 在前，保留必要别名与条件编译。
- 成员按职责组织。相邻分支使用一致的写法，不为消除外观相似的几行代码引入跨模块依赖。

## 安全改名

- 核对公开参数名、具名实参、反射、`FindProperty`、UnityEvent、文档和生成模板。移动调用点时检查 `CallerMemberName`、`nameof` 等对诊断和异常信息的影响。移动资产保留 `.meta`/GUID。
- 已有 Unity 资产受字段改名影响时，按需使用精确 `FormerlySerializedAs`，并验证真实资产的值、引用与重导入；不为不存在的外部消费者预建兼容层。
- JSON/Excel/存档键、资源地址、枚举值、布局和签名输入不随 C# 改名漂移；Json.NET 使用显式映射，JsonUtility 按真实协议定义字段。
- `keepWaiting` 等外部 override、Audio 公开 JSON 字段、`SerializedDictionary.datas/Key/Value` 是合法命名例外。
- 不借改名改变 API 形状、访问级别、初始化/求值顺序、线程、所有权、取消、异常、重入或 Unity fake-null 语义。
