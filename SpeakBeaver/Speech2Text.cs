using NAudio.Wave;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Timers;
using System.Web;
using ECommons.DalamudServices;
using WebSocket4Net;

namespace SpeakBeaver
{
    // 语音转文字，静态类，同时只能有一个语音转文字进程运行
    public static class Speech2Text
    {
        public static void Dispose()
        {
            if (timer != null)
            {
                timer.Stop();
                timer.Dispose();
                timer = null;
            }

            if (recorder != null)
            {
                recorder.DataAvailable -= OnDataAvailable;
                recorder.RecordingStopped -= OnRecordingStopped;
                try
                {
                    recorder.StopRecording();
                }
                catch (Exception)
                {
                    // 已经停止录音时忽略
                }
                recorder.Dispose();
                recorder = null;
            }

            if (webSocket != null)
            {
                webSocket.Opened -= OnOpened;
                webSocket.DataReceived -= OnDataReceived;
                webSocket.Closed -= OnClosed;
                webSocket.Error -= OnError;
                webSocket.MessageReceived -= OnMessageReceived;
                webSocket.Close();
                webSocket.Dispose();
                webSocket = null;
            }

            IsRecording = false;
            MsgToSend = "";
            MsgIsFinal = false;
            recognitionResult.Clear();
        }

        // 线程安全？？
        public static volatile string MsgToSend = "";

        // MsgToSend 是否是本次语音转写的完整最终结果
        public static volatile bool MsgIsFinal = false;

        // 讯飞流式返回的分片文本会累积到此处
        private static readonly StringBuilder recognitionResult = new();

        // NAudio Recorder
        private static WaveInEvent recorder;

        // 讯飞API限制用这个format
        private static WaveFormat format = new WaveFormat(16000, 16, 1);

        // 音频帧状态
        public enum VoiceStatus
        {
            FirstFrame = 0,
            ContinueFrame = 1,
            LastFrame = 2
        }

        // 获取当前音频输入设备字典
        public static Dictionary<int, string> GetInputDevices()
        {
            Dictionary<int, string> devices = new Dictionary<int, string>();
            for (int i = 0; i < WaveIn.DeviceCount; i++)
            {
                devices.Add(i, WaveIn.GetCapabilities(i).ProductName);
            }

            return devices;
        }

        // 根据字典中元素个数判断当前是否有麦克风连接
        public static bool HasInputDevice()
        {
#if DEBUG
            Plugin.SayBeaver($"当前有{GetInputDevices().Count}个设备");
            foreach (var (id, device) in GetInputDevices())
            {
                Plugin.SayBeaver(device);
            }
#endif
            return GetInputDevices().Count > 0;
        }

        // 记录音频输入设备的number
        public static int SelectedDevice = 0;

        public static volatile VoiceStatus status = VoiceStatus.FirstFrame;
        private static volatile bool lastFrameSent;

        // 原生WebSocket好麻烦uwu
        private static WebSocket webSocket;

        // 判断当前是否处于录音状态
        public static bool IsRecording = false;

        // 开启一次语音转文字
        public static void StartSTT()
        {
            // 如果没有连接音频设备
            if (!HasInputDevice())
            {
                Plugin.SayBeaver("未检测到音频设备，语音识别功能将无法使用，请连接音频设备后再使用语音识别");
                return;
            }
            RecStatusConfig.OnConnecting();
            IsRecording = true;
            MsgToSend = "";
            MsgIsFinal = false;
            recognitionResult.Clear();
            lastFrameSent = false;
            // 创建录音设备
            recorder = new WaveInEvent()
            {
                DeviceNumber = SelectedDevice,
                WaveFormat = format
            };
            recorder.DataAvailable += OnDataAvailable;
            recorder.RecordingStopped += OnRecordingStopped;
            // 重置音频帧状态
            status = VoiceStatus.FirstFrame;
            // 创建WebSocket
            // 验证uri的各项参数是否合法
            string uri = GetAuthUrl(Plugin.Configuration.HostUrl, Plugin.Configuration.ApiKey,
                                    Plugin.Configuration.ApiSecret);

            webSocket = new WebSocket(uri);
            // 设置WebSocket事件
            webSocket.Opened += OnOpened;
            webSocket.DataReceived += OnDataReceived;
            webSocket.Closed += OnClosed;
            webSocket.Error += OnError;
            webSocket.MessageReceived += OnMessageReceived;
            // 开启WebSocket
            webSocket.Open();
        }


        private static void OnRecordingStopped(object sender, EventArgs e)
        {
            status = VoiceStatus.LastFrame;
            Svc.Log.Info("SpeakBeaver：录制停止");
        }

        private static void OnDataAvailable(object sender, WaveInEventArgs e)
        {
            switch (status)
            {
                case VoiceStatus.FirstFrame:
                {
                    dynamic frame = new JObject();
                    frame.common = new JObject
                    {
                        { "app_id", Plugin.Configuration.AppID }
                    };
                    frame.business = new JObject
                    {
                        { "language", "zh_cn" },
                        { "domain", "iat" },
                        { "accent", "mandarin" },
                        { "nbest", Math.Clamp(Plugin.Configuration.MaxAlternatives, 1, 5) },
                        { "eos", Plugin.Configuration.NoSpeakTime },
                        { "ptt", Plugin.Configuration.AutoPunctuation ? 1 : 0 }
                    };
                    frame.data = new JObject
                    {
                        { "status", (int)VoiceStatus.FirstFrame },
                        { "format", "audio/L16;rate=16000" },
                        { "encoding", "raw" },
                        { "audio", Convert.ToBase64String(e.Buffer, 0, e.BytesRecorded) }
                    };
                    webSocket.Send(frame.ToString());
                    status = VoiceStatus.ContinueFrame;
                }
                    break;
                case VoiceStatus.ContinueFrame:
                {
                    dynamic frame = new JObject();
                    frame.data = new JObject
                    {
                        { "status", (int)VoiceStatus.ContinueFrame },
                        { "format", "audio/L16;rate=16000" },
                        { "encoding", "raw" },
                        { "audio", Convert.ToBase64String(e.Buffer, 0, e.BytesRecorded) }
                    };
                    webSocket.Send(frame.ToString());
                }
                    break;
                case VoiceStatus.LastFrame:
                {
                    if (lastFrameSent)
                    {
                        break;
                    }

                    lastFrameSent = true;
                    dynamic frame = new JObject();
                    frame.data = new JObject
                    {
                        { "status", (int)VoiceStatus.LastFrame },
                        { "format", "audio/L16;rate=16000" },
                        { "encoding", "raw" },
                        { "audio", Convert.ToBase64String(e.Buffer, 0, e.BytesRecorded) }
                    };
                    webSocket.Send(frame.ToString());
                    recorder.StopRecording();
                }
                    break;
                default:
                    break;
            }
        }

        private static void OnError(object sender, SuperSocket.ClientEngine.ErrorEventArgs e)
        {
            Svc.Log.Info("SpeakBeaver：ws错误");
            status = VoiceStatus.LastFrame;
            Svc.Log.Info(e.Exception.Message);
        }

        private static void OnMessageReceived(object sender, MessageReceivedEventArgs e)
        {
            Svc.Log.Info("SpeakBeaver：ws收到消息");
            Svc.Log.Info(e.Message);
            if (string.IsNullOrWhiteSpace(e.Message))
            {
                return;
            }

            JObject msg;
            try
            {
                msg = JObject.Parse(e.Message);
            }
            catch (JsonException ex)
            {
                Svc.Log.Error($"SpeakBeaver：无法解析讯飞返回：{ex.Message}");
                return;
            }

            if (msg.Value<int?>("code") != 0)
            {
                Svc.Log.Error($"error => {msg.Value<string>("message")},sid => {msg.Value<string>("sid")}");
                return;
            }

            var data = msg["data"] as JObject;
            if (data == null)
            {
                return;
            }

            // 讯飞在「未开启动态修正」时，每次返回的结果都是对之前结果的追加，
            // 必须累加所有分片；直接使用最后一片会把一句话拆成很多条短消息。
            if (data["result"]?["ws"] is JArray wsArray)
            {
                foreach (var item in wsArray)
                {
                    if (item["cw"] is JArray cw && cw.Count > 0)
                    {
                        recognitionResult.Append(cw[0]["w"]?.ToString());
                    }
                }
            }

            MsgToSend = recognitionResult.ToString();
            MsgIsFinal = data.Value<int?>("status") == 2;
            Svc.Log.Info($"识别结果：{MsgToSend}");

            if (MsgIsFinal)
            {
                Svc.Log.Info("识别结束");
                webSocket.Close();
            }
        }

        private static void OnClosed(object sender, EventArgs e)
        {
            Svc.Log.Info("SpeakBeaver：本次ws连接关闭");

            if (timer != null)
            {
                timer.Stop();
                timer.Dispose();
                timer = null;
            }

            if (recorder != null)
            {
                recorder.DataAvailable -= OnDataAvailable;
                recorder.RecordingStopped -= OnRecordingStopped;
                try
                {
                    recorder.StopRecording();
                }
                catch (Exception)
                {
                    // 已经停止录音时忽略
                }
                recorder.Dispose();
                recorder = null;
            }

            if (IsRecording)
            {
                RecStatusConfig.OnEnd();
            }

            IsRecording = false;

            // 没有拿到最终结果就断开连接时，不要残留半截文本
            if (!MsgIsFinal)
            {
                MsgToSend = "";
            }
        }

        private static void OnDataReceived(object sender, EventArgs e)
        {
            Svc.Log.Info("SpeakBeaver：收到ws返回信息");
        }

        private static void OnOpened(object sender, EventArgs e)
        {
            Svc.Log.Info("SpeakBeaver：ws连接开启，尝试开启录音");
            recorder.StartRecording();
            RecStatusConfig.OnStart();
            // 设置自动停止
            AutoStop(AutoStopStatus);
        }

        private static String GetAuthUrl(String hostUrl, String apiKey, String apiSecret)
        {
            Uri url = new Uri(hostUrl);
            string date = DateTime.Now.ToString("R");
            string requestLine = $"GET {url.AbsolutePath} HTTP/1.1";
            string signatureOrigin = $"host: {url.Host}\ndate: {date}\n{requestLine}";
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(apiSecret));
            var sigBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(signatureOrigin));
            string signature = Convert.ToBase64String(sigBytes);
            string authorizationOrigin =
                $@"api_key=""{apiKey}"",algorithm=""hmac-sha256"",headers=""host date request-line"",signature=""{signature}""";
            string authorization = Convert.ToBase64String(Encoding.UTF8.GetBytes(authorizationOrigin));
            UriBuilder builder = new UriBuilder()
            {
                Scheme = "wss",
                Host = url.Host,
                Path = url.AbsolutePath,
                Query =
                    $"authorization={authorization}&date={HttpUtility.UrlEncode(date).Replace("+", "%20")}&host={url.Host}",
            };
            return builder.ToString();
        }

        // 自动停止转写，停止方式：设定一个Timer，在指定时间后，将音频帧设置为LastFrame
        private static Timer timer;

        // 设置自动停止的方式，有三种：1.按照设置的时间停止 2.按照传入的时间停止 3.不自动停止
        public enum AutoStopType
        {
            // 按照设置的时间停止
            SetTime = 0,

            // 按照传入的时间停止
            PassTime = 1,

            // 不自动停止
            NoStop = 2
        }

        public static AutoStopType AutoStopStatus = AutoStopType.SetTime;
        public static int AutoStopTime = Plugin.Configuration.AutoDisconnectTime;

        private static void AutoStop(AutoStopType type)
        {
            switch (type)
            {
                case AutoStopType.SetTime:
                    // 如果设置了自动停止，且设置了停止时间
                    if (Plugin.Configuration.AutoDisconnectTime > 0 && Plugin.Configuration.AutoDisconnect)
                    {
                        Plugin.SayBeaver($"本次输入最大时间{Plugin.Configuration.AutoDisconnectTime}秒");
                        AutoStop(Plugin.Configuration.AutoDisconnectTime);
                    }

                    break;
                case AutoStopType.PassTime:
                    // 以设定的时间
                    Plugin.SayBeaver($"本次输入最大时间{AutoStopTime}秒");
                    AutoStop(AutoStopTime);
                    break;
                case AutoStopType.NoStop:
                    break;
                default:
                    break;
            }
        }

        // 单位，秒
        private static void AutoStop(int stopTime)
        {
            if (stopTime <= 0)
            {
                Svc.Log.Warning($"SpeakBeaver：自动停止时长必须大于 0（当前 {stopTime} 秒），已忽略");
                return;
            }

            if (timer != null)
            {
                timer.Stop();
                timer.Dispose();
                timer = null;
            }

            // 初始化一个timer
            timer = new Timer(stopTime * 1000);
            // 只执行一次
            timer.AutoReset = false;
            timer.Elapsed += autoChangeStatus;
            timer.Start();
        }

        private static void autoChangeStatus(object sender, ElapsedEventArgs e)
        {
            if (status == VoiceStatus.LastFrame) return;
            status = VoiceStatus.LastFrame;
            Svc.Log.Info("SpeakBeaver：自动停止转写");
        }

        public static void Stop()
        {
            status = VoiceStatus.LastFrame;
            Svc.Log.Info("SpeakBeaver：手动停止");
        }
    }
}
