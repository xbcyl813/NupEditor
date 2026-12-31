using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace NupEditor
{
    /// <summary>
    /// 中英双语支持：以中文原文作为词条 key，英文模式查表翻译。
    /// 启动时先判定语言（用户显式选择优先，否则按操作系统 UI 语言自动选择中文/英文），
    /// 再构建界面；手动选择持久化到 %APPDATA%\NupEditor\lang.txt，
    /// 选择「跟随系统」会删除该文件恢复自动判定。
    /// </summary>
    internal static partial class L10n
    {
        public static string Lang = "zh";
        public static bool Auto = true;   // true = 跟随操作系统语言；false = 用户手动指定
        private static readonly Dictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> Zh = new Dictionary<string, string>(StringComparer.Ordinal);
        private static bool loaded;

        private static string ConfigPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NupEditor", "lang.txt");

        /// <summary>按当前操作系统 UI 语言判定：中文环境 → 中文，其余 → 英文。</summary>
        public static string DetectSystemLang()
        {
            try
            {
                var ci = CultureInfo.CurrentUICulture;
                if (ci != null && !string.IsNullOrEmpty(ci.Name) &&
                    !ci.Equals(CultureInfo.InvariantCulture))
                    return ci.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
                var installed = CultureInfo.InstalledUICulture;
                if (installed != null && installed.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                    return "zh";
            }
            catch { }
            return "en";
        }

        private static void ResolveLang()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var s = File.ReadAllText(ConfigPath).Trim().ToLowerInvariant();
                    if (s == "en" || s == "english") { Lang = "en"; Auto = false; return; }
                    if (s == "zh" || s == "chinese") { Lang = "zh"; Auto = false; return; }
                }
            }
            catch { }
            Lang = DetectSystemLang();
            Auto = true;
        }

        private static void EnsureLoaded()
        {
            if (loaded) return;
            LoadDictionary();
            foreach (var kv in En)
                if (!Zh.ContainsKey(kv.Value)) Zh[kv.Value] = kv.Key;
            loaded = true;
            ResolveLang();
        }

        /// <summary>入口与窗体构建前调用：加载词典并完成语言判定。</summary>
        public static void Init()
        {
            EnsureLoaded();
            ResolveLang();
        }

        public static void SetLang(string lang)
        {
            EnsureLoaded();
            if (lang == "auto") { UseSystemLang(); return; }
            Lang = (lang == "en" || lang == "english") ? "en" : "zh";
            Auto = false;
            try
            {
                var dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(ConfigPath, Lang);
            }
            catch { }
        }

        /// <summary>恢复跟随操作系统语言，并清除手动选择记录。</summary>
        public static void UseSystemLang()
        {
            EnsureLoaded();
            Lang = DetectSystemLang();
            Auto = true;
            try { if (File.Exists(ConfigPath)) File.Delete(ConfigPath); }
            catch { }
        }

        public static string T(string key, params object[] args)
        {
            EnsureLoaded();
            string s = (Lang == "en" && En.TryGetValue(key, out var v)) ? v : key;
            if (args == null || args.Length == 0) return s;
            try { return string.Format(CultureInfo.InvariantCulture, s, args); }
            catch { return s; }
        }

        public static string Fmt(object value, string format)
        {
            if (value == null) return "";
            return value is IFormattable f
                ? f.ToString(format, CultureInfo.InvariantCulture)
                : value.ToString();
        }

        /// <summary>切换语言后刷新整个窗体及所有静态控件文案。</summary>
        public static void ApplyTo(Control root)
        {
            if (root == null) return;
            ApplyControl(root);
        }

        private static void ApplyControl(Control c)
        {
            if (c.Tag as string != "L10N_LOCK") // 语言下拉框自身不翻译
                c.Text = Translate(c.Text);
            if (c is ComboBox cmb && c.Tag as string != "L10N_LOCK")
            {
                for (int i = 0; i < cmb.Items.Count; i++)
                    if (cmb.Items[i] is string s) cmb.Items[i] = Translate(s);
            }
            if (c is DataGridView dgv)
            {
                foreach (DataGridViewColumn col in dgv.Columns)
                    col.HeaderText = Translate(col.HeaderText);
                foreach (DataGridViewRow row in dgv.Rows)
                    foreach (DataGridViewCell cell in row.Cells)
                        if (cell.Value is string cs) cell.Value = Translate(cs);
            }
            if (c is ToolStrip ts)
            {
                foreach (ToolStripItem item in ts.Items)
                    item.Text = Translate(item.Text);
            }
            foreach (Control child in c.Controls) ApplyControl(child);
        }

        private static string Translate(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (Lang == "en")
                return En.TryGetValue(s, out var en) ? en : s;
            return Zh.TryGetValue(s, out var zh) ? zh : s;
        }

        /// <summary>切换语言时重译日志中可直接匹配词条的整行（保留时间戳与带参数的动态行）。</summary>
        public static string TranslateLog(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string prefix = "";
                if (line.Length > 11 && line[0] == '[' && line[9] == ']' && line[10] == ' ')
                { prefix = line.Substring(0, 11); line = line.Substring(11); }
                string t = Translate(line);
                if (!string.Equals(t, line, StringComparison.Ordinal)) lines[i] = prefix + t;
            }
            return string.Join("\n", lines);
        }
    }
}
