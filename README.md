# GoldPriceTray 金价托盘

一个常驻 Windows 系统托盘的贵金属行情小工具，实时显示黄金、白银现货价格。

## 界面预览

| 迷你字样条 | 展开气泡 |
| --- | --- |
| ![迷你字样条](docs/images/mini-bar.png) | ![展开气泡](docs/images/bubble.png) |

## 功能

- 任务栏右下角迷你字样条：`¥金价 ｜ ¥银价`（人民币/克）
- 单击字样条原地展开为气泡：人民币克价、较上次刷新涨跌、美元/盎司价格及汇率
- 单击气泡缩回字样条，两者均可拖动换位置
- 托盘图标鼠标悬停显示价格，左键切换大小显示
- 右键菜单：显示黄金 / 显示白银、开机启动、立即刷新、退出
- 每 30 秒刷新行情，每 12 小时刷新一次美元兑人民币汇率
- 连续 5 次抓取失败后显示 `------`

## 运行

目标框架为 **.NET Framework 4.8**（Windows 10/11 系统自带，无需额外安装运行时），支持 Windows x64。

直接运行 `output\Release\GoldPriceTray.exe`。

## 构建

需要 .NET SDK（已用 8.0.428 验证）或 Visual Studio 2022，无需单独安装 .NET Framework 4.8 开发包（项目通过 `Microsoft.NETFramework.ReferenceAssemblies` NuGet 包提供引用程序集）：

```powershell
dotnet build -c Release
```

产物输出到 `output\Release\`。

## 数据来源

- 黄金 / 白银现货价：[gold-api.com](https://api.gold-api.com)（XAU、XAG，免 Key）
- 美元兑人民币汇率：[frankfurter.dev](https://frankfurter.dev)（欧洲央行数据）

## 本地数据

存放于 `%LOCALAPPDATA%\GoldPriceTray\`：

| 文件 | 说明 |
| --- | --- |
| `config.json` | 显示品种配置 |
| `state.json` | 当日首个成功价格（涨跌基准） |
| `crash.log` | 崩溃日志（如有） |
| `net.log` | 行情抓取日志（超过 512KB 自动清空） |