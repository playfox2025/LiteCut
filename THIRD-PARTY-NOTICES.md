# 第三方组件与许可

LiteCut 自身以 MIT 许可发布（见 [LICENSE](LICENSE)）。随包分发的二进制里包含一个独立的
第三方可执行文件，它有自己的许可：

| 组件 | 版本 | 许可 | 位置 |
|---|---|---|---|
| FFmpeg（gyan.dev essentials build） | 8.0.1-essentials_build | **GPLv3**（构建启用 `--enable-gpl --enable-version3`） | `tools\ffmpeg\ffmpeg.exe` |

## FFmpeg

- LiteCut **只通过独立进程调用** `ffmpeg.exe`（命令行 + 标准输入输出管道），不链接、不修改、不派生其代码。
- 再分发随包（绿色包 / 安装程序）时，请一并保留 `tools\ffmpeg\ffmpeg.exe`、`tools\ffmpeg\COPYING.GPLv3`
  与 `tools\ffmpeg\NOTICE-FFMPEG.txt`；安装程序会把它们装进安装目录的 `tools\ffmpeg\`。
- 对应源码：<https://ffmpeg.org/download.html>（8.0.1）；构建脚本与配置说明：<https://www.gyan.dev/ffmpeg/builds/>。
- 完整说明见 [tools/ffmpeg/NOTICE-FFMPEG.txt](tools/ffmpeg/NOTICE-FFMPEG.txt)；许可证全文见
  [tools/ffmpeg/COPYING.GPLv3](tools/ffmpeg/COPYING.GPLv3)。

## .NET / WPF

应用与发布包使用 .NET 10 运行时（MIT 许可，微软版权所有）。自包含发布时运行时文件随包附带，
许可信息见发布目录中的相关文件。

## 其他

`图标/` 目录下的应用图标为本项目自制；界面中的第三方产品名称（如 Premiere Pro）仅用于描述
操作逻辑的参考对象，本项目与 Adobe 无关联。
