# Foxmail 选区翻译

Windows 置顶浮窗。选中 Foxmail 邮件正文后，点击「翻译成中文」，在弹窗查看并复制简体中文译文。程序会尽量保留段落、列表、轮胎规格、型号、金额和贸易术语。

## 开始使用

1. 下载 Releases 中的 Windows ZIP 并解压，保留 EXE 与同目录的「翻译运行库」文件夹。
2. 双击 `Foxmail选区翻译.exe`，打开浮窗的「设置」。填写 OpenAI 兼容 Chat Completions 接口的完整 URL、模型和自己的 API 密钥。例如 DeepSeek 可填 `https://api.deepseek.com/chat/completions` 和 `deepseek-flash`。
3. 在 Foxmail 正文框选文字，点「翻译成中文」。只有点击翻译时，工具才会把当前选区发送到你配置的在线服务。密钥由 Windows 按当前用户加密保存在本机。

点击浮窗右上角的「—」可最小化，点击任务栏上的「Foxmail 选区翻译」可恢复。

使用 DeepSeek 官方接口的 deepseek-flash 时，工具会关闭思考模式，直接请求译文。Argos 离线备用需要另行准备运行库。

## 从源码构建

Windows 10 或 11 x64，使用系统 .NET Framework 编译器。将源码下载到本机，在此目录运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

构建产物在 `dist`。联动脚本在 `dist\翻译运行库\Foxmail联动启动.ps1`。如果希望随 Foxmail 自动打开浮窗，可在 Windows 任务计划程序设置当前用户登录时运行该脚本，选择仅在用户登录时运行，并取消运行时限。脚本会等待 Foxmail 窗口出现。

## 可选的 Argos 离线备用

在构建或解压后的「翻译运行库」中准备可执行的 Windows x64 Python 3.12 运行环境。程序从此目录调用 `python.exe` 和 `translate.py`，并从 `vendor` 导入依赖。

- 将 [Python 3.12.10 Windows x64 embeddable package](https://www.python.org/downloads/release/python-31210/) 解压到「翻译运行库」。使用另外安装的 Python 3.12 和 pip 将所需依赖安装到该目录的 `vendor`，例如在「翻译运行库」中执行 `py -3.12 -m pip install --target vendor ctranslate2==4.6.0 "setuptools<81" sentencepiece numpy sacremoses subword-nmt langid`。如缺少 VC++ 运行库，安装 Microsoft Visual C++ x64 Redistributable。
- 从 [Argos 模型索引](https://github.com/argosopentech/argospm-index) 下载 `en→zh`、`ru→en` 和 `es→en` 的 1.9 模型。用 ZIP 解压方式将三者解压到 `models`，保持模型目录 `translate-en_zh-1_9`、`translate-ru_en-1_9` 和 `translate-es_en-1_9`。
- 在浮窗设置中勾选离线备用。英语直接译成中文，俄语和西班牙语经英语转译。开启离线功能后，应用会在后台预加载语言识别和英语翻译模型，并在同一次运行中复用已经加载的模型。

## 参考项目

划词取文和服务配置参考了 [STranslate](https://github.com/STranslate/STranslate)。离线翻译使用 [Argos Translate 模型](https://github.com/argosopentech/argos-translate)。
