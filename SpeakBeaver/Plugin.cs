using System.Collections.Generic;
using System.IO;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using SpeakBeaver.Windows;

namespace SpeakBeaver
{
    public sealed class Plugin : IDalamudPlugin
    {
        public string Name => "Speak Beaver";
        private const string CommandName = "/speak";
        private const string VoiceCommandName = "/svoice";

        [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;

        public static Configuration Configuration { get; private set; } = null!;

        public WindowSystem WindowSystem = new("SpeakBeaver");

        // 状态栏
        public static IDtrBarEntry StatusEntry { get; private set; } = null!;
        public static IDtrBarEntry ChannelBarEntry { get; private set; } = null!;

        private ComboMainWindow ComboMainWindow { get; init; }
        // 语音控制
        public VoiceControlManager voiceControl;

        public Plugin()
        {
            Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            Configuration.Initialize(PluginInterface);

            // 初始化 ECommons（Svc 服务集合）
            ECommonsMain.Init(PluginInterface, this);

            // 加载插件图片
            var imagePath = Path.Combine(PluginInterface.AssemblyLocation.Directory?.FullName!, "beaver.png");
            Svc.Log.Info(imagePath);
            // 注意：GetWrapOrDefault() 只能在主线程（绘制时）调用，不能放进插件构造函数。
            if (!File.Exists(imagePath))
            {
                Svc.Log.Warning($"找不到插件图片：{imagePath}");
            }

            var beaverImage = Svc.Texture.GetFromFile(imagePath);

            // 初始化语音控制
            voiceControl = new VoiceControlManager();

            ComboMainWindow = new ComboMainWindow(this, beaverImage);

            WindowSystem.AddWindow(ComboMainWindow);

            // 初始化状态栏
            StatusEntry = Svc.DtrBar.Get(Name);
            RecStatusConfig.Status = RecStatusConfig.RecStatus.Idle;
            RecStatusConfig.UpdateStatus();
            ChannelBarEntry = Svc.DtrBar.Get(Name + " Channel");
            UpdateChannelBar();

            Svc.Commands.AddHandler(CommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = "打开Speak Beaver主界面"
            });
            Svc.Commands.AddHandler(VoiceCommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = "打开语音控制界面"
            });
            PluginInterface.UiBuilder.Draw += DrawUI;
            PluginInterface.UiBuilder.OpenConfigUi += DrawConfig;
            Svc.Framework.Update += OnFrameworkUpdate;
        }

        private void OnFrameworkUpdate(object _)
        {
            var msg = Speech2Text.MsgToSend;
            if (msg.Length != 0)
            {
                if (Speech2Text.MsgIsFinal)
                {
                    // 讯飞返回的最后一片结果，此时文本已经拼接完整。
                    Speech2Text.MsgToSend = "";
                    Speech2Text.MsgIsFinal = false;
                    RecStatusConfig.SendMsg(msg);
                }
                else if (!string.IsNullOrEmpty(Configuration.CloseWord) && msg.Contains(Configuration.CloseWord))
                {
                    // 中途的识别结果只用于检测停止词，不发送到聊天框。
                    Speech2Text.Stop();
                    Speech2Text.MsgToSend = "";
                }
            }

            var command = VoiceControlManager.Command;
            if (command.Length != 0)
            {
                VoiceControlManager.Command = "";
                Chat.SendMessage(command);
            }
            RecStatusConfig.UpdateStatus();
            UpdateChannelBar();
        }

        public void Dispose()
        {
            PluginInterface.UiBuilder.Draw -= DrawUI;
            PluginInterface.UiBuilder.OpenConfigUi -= DrawConfig;
            Svc.Framework.Update -= OnFrameworkUpdate;

            WindowSystem.RemoveAllWindows();
            ComboMainWindow.Dispose();
            StatusEntry.Dispose();
            ChannelBarEntry.Dispose();
            Svc.Commands.RemoveHandler(CommandName);
            Svc.Commands.RemoveHandler(VoiceCommandName);
            voiceControl.Dispose();
            ECommonsMain.Dispose();
        }

        private void OnCommand(string command, string args)
        {
            // 打开主界面
            if (command == CommandName && args.Equals(""))
            {
                ComboMainWindow.Toggle();
                return;
            }
            // 打开语音控制界面（与帮助文本保持一致）
            if (command == VoiceCommandName && args.Equals(""))
            {
                ComboMainWindow.Toggle();
                return;
            }
            // 更改频道，格式/speak change <频道>
            if (command == CommandName && args.StartsWith("change"))
            {
                string[] argsList = args.Split(' ');
                if (argsList.Length == 2)
                {
                    Configuration.Channel = argsList[1];
                    Configuration.Save();
                    return;
                }
            }
            // 开始一次使用默认设置的语音识别，格式/speak start
            if (command == CommandName && args.Equals("start"))
            {
                StartSTTWithArgs();
                return;
            }
            // 开始一次使用自定义限制时长的语音识别，格式/speak limit <时长> （单位，秒）
            if (command == CommandName && args.StartsWith("limit"))
            {
                string[] argsList = args.Split(' ');
                if (argsList.Length == 2)
                {
                    if (int.TryParse(argsList[1], out int limit) && limit > 0)
                    {
                        StartSTTWithArgs(limit);
                        return;
                    }
                }
                Plugin.SayBeaver("用法：/speak limit <正整数秒数>，例如：/speak limit 20");
                return;
            }
            // 开始一次无限制时长的语音识别，格式/speak unlimited
            if (command == CommandName && args.Equals("unlimited"))
            {
                StartSTTWithArgs(Speech2Text.AutoStopType.NoStop);
                return;
            }
            // 停止语音识别，格式/speak stop
            if (command == CommandName && args.Equals("stop"))
            {
                Speech2Text.Stop();
                return;
            }
            // 语音识别开启
            if (command == VoiceCommandName && args.Equals("start"))
            {
                Configuration.EnableVoiceControl = true;
                Configuration.Save();
                voiceControl.Start();
                return;
            }
            // 语音识别关闭
            if (command == VoiceCommandName && args.Equals("stop"))
            {
                Configuration.EnableVoiceControl = false;
                Configuration.Save();
                voiceControl.Stop();
                return;
            }

        }
        // 将各个命令及其帮助写成字典
        public static Dictionary<string, string> CommandHelp = new Dictionary<string, string>()
        {
            {"/speak","打开主界面"},
            {"/speak start","开始一次使用设置中参数的的语音识别"},
            {"/speak limit <时长>","开始一次使用自定义限制时长的语音识别，\n需将<时长>改为数字，单位秒\n例如：/speak limit 20"},
            {"/speak unlimited","开始一次无限制时长的语音识别"},
            {"/speak stop","停止语音识别"},
            {"/speak change <频道>","更改频道，将频道改为频道名\n例如：/speak change 小队"},
            {"/svoice","打开语音控制界面"},
            {"/svoice start","开启语音控制"},
            {"/svoice stop","关闭语音控制"}
        };

        public static string QolbarSetting =
            "H4sIAAAAAAAACqtWUimpLEhVslJKVdJRSjJSsqqGiwB5Okp5QEZwQWpitlNqYllqEVCk2EfJKhqhqhimyiM/F2RGMpCpXwzSAeRk+gPVGugZ6ABxLJAbpGQF4iklBxcAJSx0TGJrdbAY9XRD/8sZ81EMU0jOSMxLT1WAS5Fr9J6Gp8u7UY0uLkksKqHAyMY5z9YuQjcyv4B8E1+s2/d87zo0/+fnpWWmE2cmUDgpHCisowQSQqgtRtiqVAY02kjPWM9Iz0CpFgD9o8HeBwIAAA==";
        private void DrawUI()
        {
            WindowSystem.Draw();
        }

        private void DrawConfig()
        {
            ComboMainWindow.Toggle();
        }

        // 发送消息，接受的第二个参数决定了发送消息的方式
        public static void SendChatMessage(string message, bool toServer)
        {
            if (toServer)
            {
                Chat.SendMessage(message);
            }
            else
            {
                Svc.Chat.Print(message);
            }
        }

        // 开始录音，并且进行限时设置
        // 这个重载包括了两种可能，如果传入time，就用time，如果没传入time，就默认
        public void StartSTTWithArgs(int time, Speech2Text.AutoStopType type = Speech2Text.AutoStopType.PassTime)
        {
            if (!Speech2Text.IsRecording)
            {
                Speech2Text.AutoStopStatus = type;
                Speech2Text.AutoStopTime = time;
                Speech2Text.StartSTT();
            }
        }
        // 这个重载包括了两种可能，如果传入type，就用type，如果没传入type，就默认
        public void StartSTTWithArgs(Speech2Text.AutoStopType type = Speech2Text.AutoStopType.SetTime)
        {
            if (!Speech2Text.IsRecording)
            {
                Speech2Text.AutoStopStatus = type;
                Speech2Text.StartSTT();
            }
        }

        // 河狸！说话！
        public static void SayBeaver(string message)
        {
            Svc.Chat.Print(new XivChatEntry
            {
                Message = message,
                Name = "大河狸",
                Type = XivChatType.NPCDialogue
            });
        }

        // 根据当前状态，设置状态栏的值
        public static void SetStatusEntry(RecStatusConfig.RecStatus status)
        {
            // 判断当前状态
            switch (status)
            {
                case RecStatusConfig.RecStatus.Idle:
                    // 空闲状态
                    StatusEntry.Text = new SeString(new IconPayload(BitmapFontIcon.AutoTranslateBegin),
                                                    new TextPayload("空闲"),
                                                    new IconPayload(BitmapFontIcon.AutoTranslateEnd));
                    break;
                case RecStatusConfig.RecStatus.Recording:
                    // 录音状态
                    StatusEntry.Text = new SeString(new IconPayload(BitmapFontIcon.AutoTranslateBegin),
                                                    new IconPayload(BitmapFontIcon.Recording), new TextPayload("录音中"),
                                                    new IconPayload(BitmapFontIcon.AutoTranslateEnd));
                    break;
                case RecStatusConfig.RecStatus.Connecting:
                    // 识别状态
                    StatusEntry.Text = new SeString(new IconPayload(BitmapFontIcon.AutoTranslateBegin),
                                                    new TextPayload("连接中..."),
                                                    new IconPayload(BitmapFontIcon.AutoTranslateEnd));
                    break;
            }
        }

        public static void UpdateChannelBar()
        {
            ChannelBarEntry.Text = $"→{Configuration.Channel}";
        }
    }
}
