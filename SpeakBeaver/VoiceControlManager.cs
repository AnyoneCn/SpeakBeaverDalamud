using System;
using System.Globalization;
using System.Linq;
using System.Speech.Recognition;
using System.Timers;
using ECommons.DalamudServices;

namespace SpeakBeaver
{
    // 调用.net的语音识别库，完成功能：
    // 当用户说出指定的关键词时，执行指定命令
    public class VoiceControlManager : IDisposable
    {
        // 线程安全的执行命令
        public static volatile string Command = "";
        // 禁止过于频繁的调用

        private bool canCall = true;
        private Timer? timer;
        private SpeechRecognitionEngine? recEngine;

        public VoiceControlManager()
        {
            InitEngine();
        }

        // 初始化（或重新初始化）语音识别引擎。
        // 已经启动的 SpeechRecognitionEngine 再次调用 RecognizeAsync 会抛异常，
        // 重复 LoadGrammar / 订阅事件还会造成重复的语法和重复的事件触发，
        // 所以这里每次调用都重建一个干净的引擎。
        public void InitEngine()
        {
            ResetEngine();

            try
            {
                recEngine = new SpeechRecognitionEngine(new CultureInfo("zh-CN"));
                recEngine.SpeechRecognized += RecEngine_SpeechRecognized;
            }
            catch (Exception ex)
            {
                recEngine = null;
                Svc.Log.Error($"SpeakBeaver：初始化语音识别引擎失败：{ex}");
                Plugin.SayBeaver("语音控制初始化失败，请确认系统已安装中文（简体）语音识别组件。");
                return;
            }

            if (!Speech2Text.HasInputDevice())
            {
                Plugin.SayBeaver("未检测到音频设备，语音识别功能将无法使用，请连接音频设备后在语音控制设置中刷新");
                return;
            }

            try
            {
                recEngine.SetInputToDefaultAudioDevice();
                if (!LoadGrammar())
                {
                    return;
                }

                if (Plugin.Configuration.EnableVoiceControl)
                {
                    recEngine.RecognizeAsync(RecognizeMode.Multiple);
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Error($"SpeakBeaver：启动语音识别失败：{ex}");
                Plugin.SayBeaver("语音控制初始化失败，请查看日志了解详情。");
            }
        }

        private void ResetEngine()
        {
            if (recEngine == null) return;

            recEngine.SpeechRecognized -= RecEngine_SpeechRecognized;
            try
            {
                recEngine.RecognizeAsyncCancel();
            }
            catch (Exception)
            {
                // 引擎已经停止时忽略
            }

            try
            {
                recEngine.Dispose();
            }
            catch (Exception ex)
            {
                Svc.Log.Warning($"SpeakBeaver：释放旧语音识别引擎失败：{ex.Message}");
            }

            recEngine = null;
        }

        // 读取配置中的关键词并加载语法。没有有效关键词时返回 false
        private bool LoadGrammar()
        {
            if (recEngine == null) return false;

            var keywords = Plugin.Configuration.VoiceControl.Keys
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct()
                .ToArray();

            if (keywords.Length == 0)
            {
                Plugin.SayBeaver("没有可用的语音关键词，请先添加关键词");
                return false;
            }

            var grammarBuilder = new GrammarBuilder { Culture = recEngine.RecognizerInfo.Culture };
            grammarBuilder.Append(new Choices(keywords));
            recEngine.LoadGrammar(new Grammar(grammarBuilder));
            return true;
        }

        // 获取当前语音识别服务运行状态
        public string GetStatus()
        {
            if (recEngine == null) return "不可用";

            switch (recEngine.AudioState)
            {
                case AudioState.Silence:
                    return "静默";
                case AudioState.Stopped:
                    return "停止";
                case AudioState.Speech:
                    return "识别中";
                default:
                    return "未知";
            }
        }

        // 更新语法
        public void UpdateGrammar()
        {
            Plugin.SayBeaver("正在为您刷新语音识别关键词");
            if (!canCall)
            {
                return;
            }

            canCall = false;
            timer?.Dispose();
            timer = new Timer(5000) { AutoReset = false };
            timer.Elapsed += OnTimerElapsed;
            timer.Start();

            // 重建引擎会重新读取关键词，并保持“是否开启语音控制”的配置
            InitEngine();
        }

        private void OnTimerElapsed(object? sender, ElapsedEventArgs e)
        {
            canCall = true;
            timer?.Dispose();
        }

        private void RecEngine_SpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
        {
            // 当用户说出关键词时，执行指定命令
            if (Plugin.Configuration.VoiceControl.TryGetValue(e.Result.Text, out var command))
            {
                // 并不是直接执行，而是将命令写入同步的变量里
                Command = command;
            }
        }

        public void Start()
        {
            // 重新初始化并开始，避免引擎正在识别时调用 RecognizeAsync 抛异常
            InitEngine();
        }

        public void Stop()
        {
            recEngine?.RecognizeAsyncStop();
        }

        public void Dispose()
        {
            timer?.Dispose();
            timer = null;
            ResetEngine();
        }
    }
}
