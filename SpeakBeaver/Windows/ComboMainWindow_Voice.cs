using System.Linq;
using Dalamud.Bindings.ImGui;

namespace SpeakBeaver.Windows;

public partial class ComboMainWindow
{

    public void DrawVoice(VoiceControlManager voiceControl)
    {
        // 语音控制状态指示
        ImGui.Text($"当前语音服务状态：{voiceControl.GetStatus()}");
        ImGui.SameLine();
        // 增加一个Checkbox，让用户可以关闭语音服务
        bool enableVoiceControl = Plugin.Configuration.EnableVoiceControl;
        if (ImGui.Checkbox("开启语音控制", ref enableVoiceControl))
        {
            Plugin.Configuration.EnableVoiceControl = enableVoiceControl;
            Plugin.Configuration.Save();

            if (enableVoiceControl)
            {
                voiceControl.Start();
            }
            else
            {
                voiceControl.Stop();
            }
        }
        // 初始化语音控制服务
        if (ImGui.Button("初始化语音服务"))
        {
            voiceControl.InitEngine();
        }
        // 语音控制界面，让用户自定义命令
        // 添加命令按钮
        if (ImGui.Button("添加命令"))
        {
            // 避免重复添加同名关键词导致 Dictionary.Add 抛异常
            var newKeyword = "语音关键词";
            for (var i = 2; Plugin.Configuration.VoiceControl.ContainsKey(newKeyword); i++)
            {
                newKeyword = $"语音关键词{i}";
            }

            Plugin.Configuration.VoiceControl.Add(newKeyword, "命令");
            Plugin.Configuration.Save();
        }
        // 设置一个列表，有三列，第一列是关键词，第二列是命令，第三列是一个用于删除当前关键词的按钮
        ImGui.Columns(3, "语音控制列表", false);
        ImGui.SetColumnWidth(0, 200);
        ImGui.SetColumnWidth(1, 200);
        ImGui.SetColumnWidth(2, 50);
        ImGui.Text("语音关键词");
        ImGui.NextColumn();
        ImGui.Text("命令");
        ImGui.NextColumn();
        ImGui.Text("删除");
        ImGui.NextColumn();
        // 遍历快照：下面的代码会修改字典，直接 foreach 字典会抛 InvalidOperationException
        foreach (var (keyWord, command) in Plugin.Configuration.VoiceControl.ToList())
        {
            var currentKeyword = keyWord;
            var keywordInput = keyWord;
            if (ImGui.InputText($"##语音关键词{keyWord}", ref keywordInput, 100, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                // 修改关键词（不能为空，也不能和已有的关键词重名）
                if (keywordInput != keyWord && !string.IsNullOrWhiteSpace(keywordInput) &&
                    !Plugin.Configuration.VoiceControl.ContainsKey(keywordInput))
                {
                    Plugin.Configuration.VoiceControl.Remove(keyWord);
                    Plugin.Configuration.VoiceControl.Add(keywordInput, command);
                    Plugin.Configuration.Save();
                    currentKeyword = keywordInput;
                }
            }

            ImGui.NextColumn();
            var commandInput = command;
            if (ImGui.InputText($"##命令{keyWord}", ref commandInput, 200))
            {
                // 修改命令
                Plugin.Configuration.VoiceControl[currentKeyword] = commandInput;
                Plugin.Configuration.Save();
            }

            ImGui.NextColumn();
            if (ImGui.Button($"删除##{keyWord}"))
            {
                // 删除关键词
                Plugin.Configuration.VoiceControl.Remove(currentKeyword);
                Plugin.Configuration.Save();
            }

            ImGui.NextColumn();
        }
        ImGui.Columns(1);
        // 更新识别引擎语法
        if (ImGui.Button("更新识别关键词"))
        {
            // 更新识别引擎语法
            voiceControl.UpdateGrammar();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("更新识别引擎语法，每五秒只能更新一次");
        }
    }
}
