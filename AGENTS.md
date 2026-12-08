# Repository Guidelines（仓库贡献指南）

## 项目结构

这是一个运行在 64 位 Windows 上的中文磁盘管理器，使用 C# 和 .NET Framework WPF 开发。

- `src/` 存放程序源码。`App.cs` 管理排行和目录导航。`Index.cs`、`NtfsScan.cs` 和 `OrdinaryScan.cs` 分别负责 Everything 索引查询、NTFS 快速扫描和普通扫描。`Clean.cs`、`CacheCleanup.cs` 和 `CleanupFile.cs` 负责清理。界面布局和共用样式放在 `Main.xaml`、`Theme.xaml` 等文件中。
- `verification/` 存放 PowerShell 回归测试脚本、Python 测速脚本和验收报告。`界面效果图/` 存放界面参考图。
- `vendor/` 存放 Everything SDK 压缩包和采用 MIT 许可证的 `folder-size` 参考源码。`portable/` 是默认构建输出目录，`交付/` 存放打包好的版本。

## 构建、运行与测试

在项目根目录使用 64 位 Windows PowerShell 执行以下命令。构建使用 Windows 自带的 .NET Framework 编译器和 WPF 程序集。`App.config` 指定的运行环境为 .NET Framework 4.7.1。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -OutputDirectory 'verification\dev-build'
& .\verification\dev-build\CDriveManager.exe
powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File .\verification\verify-cache-actions.ps1 -Exe '.\verification\dev-build\CDriveManager.exe' -ReportPath '.\verification\dev-build\cache.json'
```

三行命令依次构建便携版、启动程序、用临时样本验证缓存清理。打包时将 EXE、配置文件、SDK DLL 和许可证文件放在一起。

## 代码风格

使用 4 个空格缩进，并沿用附近 C#、XAML 和 PowerShell 代码的格式。C# 类型和方法使用大驼峰命名，如 `ReadWindow`。局部变量使用小驼峰命名，如 `driveRoot`。用户可见的文字使用中文，共用样式放在 `Theme.xaml`。使用 `build.ps1` 中的编译器支持的语法，改完后运行构建检查能否编译。

## 验收要求

按改动范围选择 `verification/verify-*.ps1` 脚本。各脚本指定 EXE 和报告路径的参数可能不同，运行前先查看脚本参数。WPF 测试使用带 `-STA` 的 Windows PowerShell。运行 `verify-unindexed-drive.ps1` 前，确保 Everything 正在运行且有空闲盘符。清理和回收站测试使用专门创建的样本。记录受测 EXE 的哈希、已执行的检查和待完成的桌面验收。

## 提交与合并请求

通过 Git 提交时，使用简短的动词开头标题，每次提交聚焦一项改动。便携版、发布包和自动生成的验收产物保存在本地，构建所需的 `vendor/Everything-SDK.zip` 随源码提交。合并请求中写明复现步骤和验证结果，界面有可见变化时附截图，有对应的问题单时附链接。
