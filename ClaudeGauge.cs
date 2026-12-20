// ClaudeGauge.cs - Claude usage cluster overlay (C# 5 compatible, builds with Windows' built-in csc.exe)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ClaudeGaugeApp
{
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

        public const int WM_NCLBUTTONDOWN = 0xA1;
        public const int HTCAPTION = 2;
        public const int WM_HOTKEY = 0x0312;
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x20;
        public const int WS_EX_LAYERED = 0x80000;
        public const int WS_EX_TOOLWINDOW = 0x80;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint MOD_ALT = 1;
        public const uint MOD_CONTROL = 2;
        public const uint MOD_NOREPEAT = 0x4000;
    }

    // ------------------------------------------------------------------ settings
    class Settings
    {
        public int X = int.MinValue, Y = int.MinValue;
        public double Scale = 0.75;
        public int OpacityPct = 90;
        public bool TopMost = true, Locked = false;
        public bool ShowFive = true, ShowWeek = true, ShowApi = true;
        public int IntervalSec = 60;
        public string ApiKeyEnc = "";
        public string UpdateUrl = "https://raw.githubusercontent.com/SnoWhite75/claude-gauge/main/";
        public bool AutoUpdate = true;
        public bool AutoRenew = true;
        public bool Probe = true;
        public int FailedVersion = 0;

        static string FilePath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeGauge");
            return Path.Combine(dir, "settings.ini");
        }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                string p = FilePath();
                if (File.Exists(p))
                {
                    foreach (string line in File.ReadAllLines(p, Encoding.UTF8))
                    {
                        int i = line.IndexOf('=');
                        if (i <= 0) continue;
                        string k = line.Substring(0, i).Trim();
                        string v = line.Substring(i + 1).Trim();
                        switch (k)
                        {
                            case "x": int.TryParse(v, out s.X); break;
                            case "y": int.TryParse(v, out s.Y); break;
                            case "scale": double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out s.Scale); break;
                            case "opacity": int.TryParse(v, out s.OpacityPct); break;
                            case "topmost": s.TopMost = v == "1"; break;
                            case "locked": s.Locked = v == "1"; break;
                            case "five": s.ShowFive = v == "1"; break;
                            case "week": s.ShowWeek = v == "1"; break;
                            case "api": s.ShowApi = v == "1"; break;
                            case "interval": int.TryParse(v, out s.IntervalSec); break;
                            case "apikey": s.ApiKeyEnc = v; break;
                            case "updateurl": if (v.Length > 0) s.UpdateUrl = v; break;
                            case "autoupdate": s.AutoUpdate = v == "1"; break;
                            case "autorenew": s.AutoRenew = v == "1"; break;
                            case "probe": s.Probe = v == "1"; break;
                            case "failedver": int.TryParse(v, out s.FailedVersion); break;
                        }
                    }
                }
            }
            catch { }
            if (s.Scale < 0.35 || s.Scale > 2.0) s.Scale = 0.75;
            if (s.OpacityPct < 20 || s.OpacityPct > 100) s.OpacityPct = 90;
            if (s.IntervalSec < 30) s.IntervalSec = 60;
            return s;
        }

        public void Save()
        {
            try
            {
                string p = FilePath();
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                List<string> l = new List<string>();
                l.Add("x=" + X);
                l.Add("y=" + Y);
                l.Add("scale=" + Scale.ToString("0.###", CultureInfo.InvariantCulture));
                l.Add("opacity=" + OpacityPct);
                l.Add("topmost=" + (TopMost ? "1" : "0"));
                l.Add("locked=" + (Locked ? "1" : "0"));
                l.Add("five=" + (ShowFive ? "1" : "0"));
                l.Add("week=" + (ShowWeek ? "1" : "0"));
                l.Add("api=" + (ShowApi ? "1" : "0"));
                l.Add("interval=" + IntervalSec);
                l.Add("apikey=" + ApiKeyEnc);
                l.Add("updateurl=" + UpdateUrl);
                l.Add("autoupdate=" + (AutoUpdate ? "1" : "0"));
                l.Add("autorenew=" + (AutoRenew ? "1" : "0"));
                l.Add("probe=" + (Probe ? "1" : "0"));
                l.Add("failedver=" + FailedVersion);
                File.WriteAllLines(p, l.ToArray(), Encoding.UTF8);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ data
    class SubResult
    {
        public bool Ok;
        public string Msg = "";
        public double Five = -1, Week = -1;
        public DateTime FiveReset = DateTime.MinValue, WeekReset = DateTime.MinValue;
        public string Plan = "";
        public bool Backoff;
        public bool Expired;
        public string Note = "";
        public bool Stale;
        public DateTime Saved = DateTime.MinValue;
    }

    class ApiResult
    {
        public bool Ok;
        public string Msg = "";
        public long ReqRem = -1, ReqLim = -1, TokRem = -1, TokLim = -1;
    }

    class Http
    {
        public int Status;
        public string Body = "";
        public WebHeaderCollection Headers;
        public string Error;
    }

    // minimal JSON parser (objects -> Dictionary, arrays -> List, numbers -> double)
    static class MiniJson
    {
        public static object Parse(string s)
        {
            int i = 0;
            return Val(s, ref i);
        }

        static void Ws(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static object Val(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("eof");
            char c = s[i];
            if (c == '{')
            {
                i++;
                Dictionary<string, object> d = new Dictionary<string, object>();
                Ws(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i);
                    string k = Str(s, ref i);
                    Ws(s, ref i);
                    if (s[i] != ':') throw new FormatException("colon");
                    i++;
                    d[k] = Val(s, ref i);
                    Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') { i++; return d; }
                    throw new FormatException("object");
                }
            }
            if (c == '[')
            {
                i++;
                List<object> l = new List<object>();
                Ws(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Val(s, ref i));
                    Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == ']') { i++; return l; }
                    throw new FormatException("array");
                }
            }
            if (c == '"') return Str(s, ref i);
            if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int st0 = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == st0) throw new FormatException("token");
            return double.Parse(s.Substring(st0, i - st0), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Str(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("string");
            i++;
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\')
                {
                    char n = s[i++];
                    switch (n)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                            i += 4;
                            break;
                        default: sb.Append(n); break;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    static class Fetcher
    {
        public static Http Send(string method, string url, Dictionary<string, string> headers, string body)
        {
            Http res = new Http();
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.UserAgent = "ClaudeGauge/1.0";
                req.Accept = "application/json";
                foreach (KeyValuePair<string, string> kv in headers) req.Headers[kv.Key] = kv.Value;
                if (body != null)
                {
                    byte[] data = Encoding.UTF8.GetBytes(body);
                    req.ContentType = "application/json";
                    req.ContentLength = data.Length;
                    using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) Fill(res, resp);
            }
            catch (WebException ex)
            {
                HttpWebResponse resp = ex.Response as HttpWebResponse;
                if (resp != null) { using (resp) { Fill(res, resp); } }
                else res.Error = ex.Message;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
            }
            return res;
        }

        static void Fill(Http res, HttpWebResponse resp)
        {
            res.Status = (int)resp.StatusCode;
            res.Headers = resp.Headers;
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) res.Body = sr.ReadToEnd();
        }

        // ---- subscription usage (Claude Code OAuth login on this PC) ----
        public static string ConfigDir()
        {
            string d = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(d))
                d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return d;
        }

        static double ReadUtil(Dictionary<string, object> root, string key, out DateTime reset)
        {
            reset = DateTime.MinValue;
            object o;
            if (!root.TryGetValue(key, out o) || o == null) return -1;
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) return -1;
            double val = -1;
            object u;
            if (d.TryGetValue("utilization", out u) && u != null)
                val = Convert.ToDouble(u, CultureInfo.InvariantCulture);
            object r;
            if (d.TryGetValue("resets_at", out r) && r != null)
            {
                DateTime t;
                if (DateTime.TryParse(r.ToString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t))
                    reset = t;
            }
            return val;
        }

        static SubResult Fail(string msg) { SubResult r = new SubResult(); r.Msg = msg; return r; }

        static string KeyList(Dictionary<string, object> d)
        {
            if (d == null) return "-";
            List<string> k = new List<string>(d.Keys);
            return k.Count == 0 ? "(비어 있음)" : string.Join(", ", k.ToArray());
        }

        // claudeAiOauth 항목을 먼저 찾고, 없으면 accessToken 을 가진 다른 항목도 찾아요.
        static Dictionary<string, object> FindOauth(Dictionary<string, object> root)
        {
            if (root == null) return null;
            object o;
            if (root.TryGetValue("claudeAiOauth", out o))
            {
                Dictionary<string, object> d0 = o as Dictionary<string, object>;
                if (d0 != null) return d0;
            }
            foreach (KeyValuePair<string, object> kv in root)
            {
                Dictionary<string, object> d = kv.Value as Dictionary<string, object>;
                if (d != null && d.ContainsKey("accessToken")) return d;
            }
            if (root.ContainsKey("accessToken")) return root;
            return null;
        }

        // 로그인 정보의 "항목 이름"만 보여줘요. 토큰 값은 절대 포함하지 않아요.
        static void ListTree(StringBuilder sb, string path, int depth, int maxDepth)
        {
            try
            {
                if (!Directory.Exists(path)) return;
                string pad = new string(' ', depth * 2);
                int n = 0;
                foreach (string e in Directory.GetFileSystemEntries(path))
                {
                    if (++n > 25) { sb.AppendLine(pad + "..."); break; }
                    string nm = Path.GetFileName(e);
                    if (Directory.Exists(e))
                    {
                        sb.AppendLine(pad + "[폴더] " + nm);
                        if (depth < maxDepth) ListTree(sb, e, depth + 1, maxDepth);
                    }
                    else sb.AppendLine(pad + nm + " (" + new FileInfo(e).Length + " bytes)");
                }
            }
            catch { }
        }

        public static string Diagnose()
        {
            StringBuilder sb = new StringBuilder();
            string dir = ConfigDir();
            sb.AppendLine("설정 폴더: " + dir);
            string path = Path.Combine(dir, ".credentials.json");
            if (!File.Exists(path))
            {
                sb.AppendLine("로그인 파일(.credentials.json): 없음");
            }
            else
            {
                FileInfo fi = new FileInfo(path);
                sb.AppendLine("로그인 파일: 있음 (" + fi.Length + " bytes, 수정 " + fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm") + ")");
                try
                {
                    string json;
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                        json = sr.ReadToEnd();
                    Dictionary<string, object> root = MiniJson.Parse(json) as Dictionary<string, object>;
                    sb.AppendLine("최상위 항목: " + KeyList(root));
                    Dictionary<string, object> oauth = FindOauth(root);
                    if (oauth == null) sb.AppendLine("토큰 항목: 없음");
                    else
                    {
                        sb.AppendLine("토큰 항목의 키: " + KeyList(oauth));
                        sb.AppendLine("accessToken: " + (oauth.ContainsKey("accessToken") && oauth["accessToken"] != null ? "있음" : "없음"));
                        sb.AppendLine("refreshToken: " + (oauth.ContainsKey("refreshToken") && oauth["refreshToken"] != null ? "있음" : "없음"));
                        if (oauth.ContainsKey("expiresAt") && oauth["expiresAt"] != null)
                        {
                            long exp = Convert.ToInt64(oauth["expiresAt"], CultureInfo.InvariantCulture);
                            DateTime t = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(exp).ToLocalTime();
                            sb.AppendLine("만료 시각: " + t.ToString("yyyy-MM-dd HH:mm") + (t < DateTime.Now ? " (이미 지남)" : ""));
                        }
                    }
                }
                catch (Exception ex) { sb.AppendLine("읽기 오류: " + Short(ex.Message)); }
            }
            try
            {
                List<KeyValuePair<string, string>> cms = CredMan.ReadAll();
                sb.AppendLine("Windows 자격 증명 관리자의 Claude 항목: " + cms.Count + "개");
                foreach (KeyValuePair<string, string> cred in cms)
                {
                    string keys = "-";
                    try
                    {
                        Dictionary<string, object> r2 = MiniJson.Parse(cred.Value) as Dictionary<string, object>;
                        Dictionary<string, object> o2 = FindOauth(r2);
                        keys = KeyList(r2) + (o2 != null ? " / 토큰 키: " + KeyList(o2) : "");
                    }
                    catch { keys = "(JSON 아님, " + cred.Value.Length + "자)"; }
                    sb.AppendLine("  - " + cred.Key + " : " + keys);
                }
            }
            catch (Exception ex) { sb.AppendLine("자격 증명 관리자 읽기 오류: " + Short(ex.Message)); }
            try
            {
                string rp = StatusBridge.FilePath();
                sb.AppendLine("상태줄 데이터(rate.json): " + (File.Exists(rp) ? "있음 (수정 " + new FileInfo(rp).LastWriteTime.ToString("yyyy-MM-dd HH:mm") + ")" : "없음"));
                string sp = Path.Combine(dir, "settings.json");
                string st0 = File.Exists(sp) ? File.ReadAllText(sp, Encoding.UTF8) : "";
                sb.AppendLine("상태줄 연결: " + (st0.IndexOf("--statusline") >= 0 ? "됨" : "안 됨"));
            }
            catch { }
            try
            {
                sb.AppendLine("설정 폴더 안 파일(이름만):");
                foreach (string fpath in Directory.GetFileSystemEntries(dir))
                {
                    string nm = Path.GetFileName(fpath);
                    if (Directory.Exists(fpath)) sb.AppendLine("  [폴더] " + nm);
                    else sb.AppendLine("  " + nm + " (" + new FileInfo(fpath).Length + " bytes)");
                }
                string cj = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");
                if (File.Exists(cj))
                {
                    Dictionary<string, object> cr = MiniJson.Parse(File.ReadAllText(cj, Encoding.UTF8)) as Dictionary<string, object>;
                    sb.AppendLine(".claude.json 최상위 항목: " + KeyList(cr));
                }
                foreach (string baseDir in new string[] { Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
                {
                    foreach (string cd in Directory.GetDirectories(baseDir, "*laude*"))
                    {
                        sb.AppendLine("앱 데이터 폴더: " + cd);
                        string low = cd.ToLowerInvariant();
                        if (low.EndsWith("claude code") || low.EndsWith("claude-cli-nodejs")) ListTree(sb, cd, 1, 3);
                    }
                }
                ListTree(sb, Path.Combine(dir, "state"), 1, 2);
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey("Environment"))
                {
                    if (rk != null)
                    {
                        bool has = false;
                        foreach (string vn in rk.GetValueNames()) if (vn.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || vn.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase)) { sb.AppendLine("사용자 환경변수(이름만): " + vn); has = true; }
                        if (!has) sb.AppendLine("사용자 환경변수 중 CLAUDE/ANTHROPIC 항목: 없음");
                    }
                }
            }
            catch (Exception ex) { sb.AppendLine("파일 목록 오류: " + Short(ex.Message)); }
            sb.AppendLine("CLAUDE_CODE_OAUTH_TOKEN 환경변수: " + (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN")) ? "없음" : "있음"));
            return sb.ToString();
        }

        public static bool ProbeEnabled = true;

        public static SubResult FetchSub()
        {
            SubResult r = FetchSubApi();
            if (r.Ok) return r;
            SubResult b = StatusBridge.Read();
            bool fresh = b != null && (DateTime.UtcNow - b.Saved).TotalMinutes < 10;
            // 토큰을 못 읽을 때는 claude 를 화면 없이 한 번 실행해서 사용량을 받아와요 (10분에 한 번)
            if (!fresh && ProbeEnabled && (DateTime.UtcNow - StatusBridge.LastProbe).TotalMinutes >= 10)
            {
                if (StatusBridge.ProbeHeadless()) b = StatusBridge.Read();
            }
            if (b != null) { b.Plan = r.Plan; return b; }
            return r;
        }

        static SubResult FetchSubApi()
        {
            string token = null, plan = "";
            try
            {
                string path = Path.Combine(ConfigDir(), ".credentials.json");
                Dictionary<string, object> oauth = null;
                bool haveFile = File.Exists(path);
                if (haveFile)
                {
                    string json;
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                        json = sr.ReadToEnd();
                    oauth = FindOauth(MiniJson.Parse(json) as Dictionary<string, object>);
                }
                if (oauth == null || !oauth.ContainsKey("accessToken") || oauth["accessToken"] == null)
                {
                    // 새 Claude Code는 로그인을 Windows 자격 증명 관리자에 저장해요
                    foreach (KeyValuePair<string, string> cred in CredMan.ReadAll())
                    {
                        try
                        {
                            Dictionary<string, object> o2 = FindOauth(MiniJson.Parse(cred.Value) as Dictionary<string, object>);
                            if (o2 != null && o2.ContainsKey("accessToken") && o2["accessToken"] != null) { oauth = o2; break; }
                        }
                        catch { }
                    }
                }
                if (oauth == null && !haveFile)
                    return Fail("Claude Code 로그인 정보가 없어요. 이 PC에서 Claude Code로 로그인해 주세요");
                if (oauth == null || !oauth.ContainsKey("accessToken") || oauth["accessToken"] == null)
                {
                    SubResult nt = Fail("로그인 토큰을 찾지 못했어요. 우클릭 메뉴의 '로그인 상태 진단'을 눌러 주세요");
                    nt.Expired = true;
                    return nt;
                }
                token = oauth["accessToken"].ToString();
                if (oauth.ContainsKey("subscriptionType") && oauth["subscriptionType"] != null)
                    plan = oauth["subscriptionType"].ToString().ToUpperInvariant();
                if (oauth.ContainsKey("rateLimitTier") && oauth["rateLimitTier"] != null)
                {
                    string tier = oauth["rateLimitTier"].ToString();
                    if (tier.Contains("20x")) plan += " 20x";
                    else if (tier.Contains("5x")) plan += " 5x";
                }
                if (oauth.ContainsKey("expiresAt") && oauth["expiresAt"] != null)
                {
                    long exp = Convert.ToInt64(oauth["expiresAt"], CultureInfo.InvariantCulture);
                    double nowMs = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    if (exp > 0 && nowMs >= exp)
                    {
                        SubResult e = Fail("로그인 토큰이 만료됐어요. 메뉴의 '로그인 갱신'을 눌러 주세요");
                        e.Plan = plan;
                        e.Expired = true;
                        return e;
                    }
                }
            }
            catch (Exception ex)
            {
                return Fail("로그인 정보를 읽지 못했어요: " + Short(ex.Message));
            }

            Dictionary<string, string> h = new Dictionary<string, string>();
            h["Authorization"] = "Bearer " + token;
            h["anthropic-beta"] = "oauth-2025-04-20";
            Http r = Send("GET", "https://api.anthropic.com/api/oauth/usage", h, null);
            if (r.Error != null) { SubResult e = Fail("네트워크 오류: " + Short(r.Error)); e.Plan = plan; return e; }
            if (r.Status == 200)
            {
                try
                {
                    Dictionary<string, object> root = MiniJson.Parse(r.Body) as Dictionary<string, object>;
                    SubResult ok = new SubResult();
                    ok.Ok = true;
                    ok.Plan = plan;
                    ok.Five = ReadUtil(root, "five_hour", out ok.FiveReset);
                    ok.Week = ReadUtil(root, "seven_day", out ok.WeekReset);
                    return ok;
                }
                catch (Exception ex)
                {
                    SubResult e = Fail("응답을 해석하지 못했어요: " + Short(ex.Message)); e.Plan = plan; return e;
                }
            }
            SubResult f;
            if (r.Status == 401) { f = Fail("로그인이 만료됐어요. 메뉴의 '로그인 갱신'을 눌러 주세요"); f.Expired = true; }
            else if (r.Status == 403) f = Fail("권한이 부족해요. 터미널에서 claude auth login 으로 다시 로그인해 주세요");
            else if (r.Status == 429) { f = Fail("요청이 많아 잠시 쉬는 중이에요"); f.Backoff = true; }
            else f = Fail("서버 응답 오류 (" + r.Status + ")");
            f.Plan = plan;
            return f;
        }

        static string Short(string s)
        {
            if (s == null) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > 60 ? s.Substring(0, 60) + "..." : s;
        }

        // ---- API rate limit (optional, needs an API key) ----
        static long HeaderLong(WebHeaderCollection h, string name)
        {
            if (h == null) return -1;
            string v = h[name];
            long n;
            if (v != null && long.TryParse(v, out n)) return n;
            return -1;
        }

        public static ApiResult FetchApi(string key)
        {
            ApiResult a = new ApiResult();
            Dictionary<string, string> h = new Dictionary<string, string>();
            h["x-api-key"] = key;
            h["anthropic-version"] = "2023-06-01";
            string body = "{\"model\":\"claude-haiku-5-5\",\"max_tokens\":1,\"messages\":[{\"role\":\"user\",\"content\":\".\"}]}";
            Http r = Send("POST", "https://api.anthropic.com/v1/messages", h, body);
            if (r.Error != null) { a.Msg = "네트워크 오류: " + Short(r.Error); return a; }
            if (r.Status == 401 || r.Status == 403) { a.Msg = "API 키가 올바르지 않아요"; return a; }
            if (r.Headers == null) { a.Msg = "응답 오류 (" + r.Status + ")"; return a; }
            a.ReqRem = HeaderLong(r.Headers, "anthropic-ratelimit-requests-remaining");
            a.ReqLim = HeaderLong(r.Headers, "anthropic-ratelimit-requests-limit");
            a.TokRem = HeaderLong(r.Headers, "anthropic-ratelimit-tokens-remaining");
            a.TokLim = HeaderLong(r.Headers, "anthropic-ratelimit-tokens-limit");
            if (a.TokLim < 0)
            {
                a.TokRem = HeaderLong(r.Headers, "anthropic-ratelimit-input-tokens-remaining");
                a.TokLim = HeaderLong(r.Headers, "anthropic-ratelimit-input-tokens-limit");
            }
            if (a.ReqLim < 0 && a.TokLim < 0) { a.Msg = "한도 정보를 받지 못했어요 (" + r.Status + ")"; return a; }
            a.Ok = true;
            return a;
        }
    }

    // ------------------------------------------------------------------ token renew (runs the official claude once)
    // ------------------------------------------------------------------ Claude Code status line bridge (no token needed)
    // Claude Code가 상태줄 명령에 넘겨주는 JSON 안의 rate_limits 를 파일로 저장해 두고 읽어요.
    static class StatusBridge
    {
        public static string FilePath() { return Path.Combine(AppInfo.DataDir(), "rate.json"); }

        static DateTime FromEpoch(double v)
        {
            if (v > 1e11) v /= 1000.0;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(v);
        }

        static double ToEpochSec(DateTime t)
        {
            if (t == DateTime.MinValue) return 0;
            return (t - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        static DateTime ParseReset(object r)
        {
            if (r == null) return DateTime.MinValue;
            try
            {
                string str = r as string;
                if (str != null)
                {
                    DateTime t;
                    if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) return t;
                    double dd;
                    if (double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out dd)) return FromEpoch(dd);
                    return DateTime.MinValue;
                }
                return FromEpoch(Convert.ToDouble(r, CultureInfo.InvariantCulture));
            }
            catch { return DateTime.MinValue; }
        }

        static void ReadWin(Dictionary<string, object> rl, string[] names, out double pct, out DateTime reset)
        {
            pct = -1; reset = DateTime.MinValue;
            foreach (string n in names)
            {
                object o;
                if (!rl.TryGetValue(n, out o)) continue;
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d == null) continue;
                object u;
                if (d.TryGetValue("used_percentage", out u) && u != null) pct = Convert.ToDouble(u, CultureInfo.InvariantCulture);
                else if (d.TryGetValue("utilization", out u) && u != null) pct = Convert.ToDouble(u, CultureInfo.InvariantCulture);
                object r;
                if (d.TryGetValue("resets_at", out r)) reset = ParseReset(r);
                return;
            }
        }

        public static void Save(double f, DateTime fr, double w, DateTime wr)
        {
            double nowMs = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            string c = "{\"t\":" + nowMs.ToString("F0", CultureInfo.InvariantCulture) +
                       ",\"f\":" + f.ToString("F1", CultureInfo.InvariantCulture) +
                       ",\"fr\":" + ToEpochSec(fr).ToString("F0", CultureInfo.InvariantCulture) +
                       ",\"w\":" + w.ToString("F1", CultureInfo.InvariantCulture) +
                       ",\"wr\":" + ToEpochSec(wr).ToString("F0", CultureInfo.InvariantCulture) + "}";
            File.WriteAllText(FilePath(), c, new UTF8Encoding(false));
        }

        // ---- 화면 없이 claude 를 한 번 실행해서 사용량을 받아오는 방법 (사용자가 따로 할 일이 없어요)
        static DateTime lastProbe = DateTime.MinValue;
        public static DateTime LastProbe { get { return lastProbe; } }

        static void ReadUnified(Dictionary<string, object> u, string key, ref double pct, ref DateTime reset)
        {
            object o;
            if (!u.TryGetValue(key, out o)) return;
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) return;
            object ut;
            if (d.TryGetValue("utilization", out ut) && ut != null)
            {
                double v = Convert.ToDouble(ut, CultureInfo.InvariantCulture);
                pct = v <= 1.0 ? v * 100.0 : v;
            }
            object rs;
            if (d.TryGetValue("resetsAt", out rs)) reset = ParseReset(rs);
        }

        static bool ParseStream(string output, out double f, out DateTime fr, out double w, out DateTime wr)
        {
            f = -1; w = -1; fr = DateTime.MinValue; wr = DateTime.MinValue;
            foreach (string line in output.Split('\n'))
            {
                string l = line.Trim();
                if (l.Length < 2 || l[0] != '{' || l.IndexOf("rate_limit_event") < 0) continue;
                try
                {
                    Dictionary<string, object> d = MiniJson.Parse(l) as Dictionary<string, object>;
                    object o;
                    if (d == null || !d.TryGetValue("rate_limit_info", out o)) continue;
                    Dictionary<string, object> info = o as Dictionary<string, object>;
                    if (info == null) continue;
                    object uw;
                    if (info.TryGetValue("unifiedWindows", out uw))
                    {
                        Dictionary<string, object> u = uw as Dictionary<string, object>;
                        if (u != null)
                        {
                            ReadUnified(u, "five_hour", ref f, ref fr);
                            ReadUnified(u, "seven_day", ref w, ref wr);
                        }
                    }
                    object t, ut, rs;
                    if (info.TryGetValue("rateLimitType", out t) && info.TryGetValue("utilization", out ut) && ut != null)
                    {
                        double v = Convert.ToDouble(ut, CultureInfo.InvariantCulture);
                        v = v <= 1.0 ? v * 100.0 : v;
                        DateTime rt = DateTime.MinValue;
                        if (info.TryGetValue("resetsAt", out rs)) rt = ParseReset(rs);
                        string ty = t as string;
                        if (ty == "five_hour" && f < 0) { f = v; fr = rt; }
                        else if (ty == "seven_day" && w < 0) { w = v; wr = rt; }
                    }
                }
                catch { }
            }
            return f >= 0 || w >= 0;
        }

        // 진단용: 한 번 실행해서 무슨 일이 일어났는지 보여줘요 (토큰·대화 내용은 포함하지 않아요)
        public static string ProbeReport()
        {
            StringBuilder sb = new StringBuilder();
            string err;
            string outp = TokenRefresher.CaptureFull("-p \".\" --output-format stream-json --verbose", 90000, out err);
            sb.AppendLine("출력 " + outp.Length + "자");
            List<string> types = new List<string>();
            List<string> rl = new List<string>();
            foreach (string line in outp.Split('\n'))
            {
                string l = line.Trim();
                if (l.Length < 2 || l[0] != '{') continue;
                try
                {
                    Dictionary<string, object> d = MiniJson.Parse(l) as Dictionary<string, object>;
                    object t;
                    if (d != null && d.TryGetValue("type", out t) && t != null)
                    {
                        string ts = t.ToString();
                        if (!types.Contains(ts)) types.Add(ts);
                        if (ts == "rate_limit_event") rl.Add(l.Length > 500 ? l.Substring(0, 500) + "..." : l);
                    }
                }
                catch { }
            }
            sb.AppendLine("이벤트 종류: " + (types.Count == 0 ? "(없음)" : string.Join(", ", types.ToArray())));
            foreach (string x in rl) sb.AppendLine("rate_limit_event: " + x);
            if (rl.Count == 0) sb.AppendLine("rate_limit_event: 없음");
            double f, w; DateTime fr, wr;
            sb.AppendLine("사용률 해석: " + (ParseStream(outp, out f, out fr, out w, out wr) ? "성공 (5시간 " + f.ToString("F1", CultureInfo.InvariantCulture) + "%, 주간 " + w.ToString("F1", CultureInfo.InvariantCulture) + "%)" : "값을 찾지 못함"));
            if (err.Length > 0) sb.AppendLine("오류 출력: " + (err.Length > 400 ? err.Substring(0, 400) + "..." : err));
            string uerr;
            string uo = TokenRefresher.CaptureFull("-p \"/usage\"", 60000, out uerr).Trim();
            sb.AppendLine("/usage 시험: " + (uo.Length == 0 ? "(출력 없음) " + uerr : (uo.Length > 700 ? uo.Substring(0, 700) + "..." : uo)));
            return sb.ToString();
        }

        public static bool ProbeHeadless()
        {
            lastProbe = DateTime.UtcNow;
            string[] argSets = {
                "-p \".\" --model haiku --output-format stream-json --verbose --no-session-persistence",
                "-p \".\" --output-format stream-json --verbose"
            };
            foreach (string a in argSets)
            {
                string outp = TokenRefresher.CaptureFull(a, 90000);
                double f, w; DateTime fr, wr;
                if (outp.Length > 0 && ParseStream(outp, out f, out fr, out w, out wr))
                {
                    Save(f, fr, w, wr);
                    return true;
                }
            }
            return false;
        }

        // `ClaudeGauge.exe --statusline` : 표준입력의 JSON 을 읽어 파일에 저장하고 짧은 글자를 출력해요
        public static void Run()
        {
            string json = "";
            try
            {
                using (StreamReader sr = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8))
                    json = sr.ReadToEnd();
            }
            catch { }
            string text = "";
            try
            {
                Dictionary<string, object> root = MiniJson.Parse(json) as Dictionary<string, object>;
                object o;
                Dictionary<string, object> rl = (root != null && root.TryGetValue("rate_limits", out o)) ? o as Dictionary<string, object> : null;
                if (rl != null)
                {
                    double f, w; DateTime fr, wr;
                    ReadWin(rl, new string[] { "five_hour", "session" }, out f, out fr);
                    ReadWin(rl, new string[] { "seven_day", "weekly" }, out w, out wr);
                    if (f >= 0 || w >= 0)
                    {
                        Save(f, fr, w, wr);
                        text = "5h " + (f >= 0 ? Math.Round(f).ToString(CultureInfo.InvariantCulture) + "%" : "-") + "  7d " + (w >= 0 ? Math.Round(w).ToString(CultureInfo.InvariantCulture) + "%" : "-");
                    }
                }
            }
            catch { }
            try
            {
                byte[] b = Encoding.UTF8.GetBytes(text);
                using (Stream so = Console.OpenStandardOutput()) so.Write(b, 0, b.Length);
            }
            catch { }
        }

        // 저장된 값을 읽어요. 없으면 null
        public static SubResult Read()
        {
            try
            {
                string path = FilePath();
                if (!File.Exists(path)) return null;
                Dictionary<string, object> d = MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                if (d == null) return null;
                double tMs = Convert.ToDouble(d["t"], CultureInfo.InvariantCulture);
                DateTime saved = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(tMs);
                double f = Convert.ToDouble(d["f"], CultureInfo.InvariantCulture);
                double w = Convert.ToDouble(d["w"], CultureInfo.InvariantCulture);
                double fr = Convert.ToDouble(d["fr"], CultureInfo.InvariantCulture);
                double wr = Convert.ToDouble(d["wr"], CultureInfo.InvariantCulture);
                SubResult r = new SubResult();
                r.Ok = true;
                r.FiveReset = fr > 0 ? FromEpoch(fr) : DateTime.MinValue;
                r.WeekReset = wr > 0 ? FromEpoch(wr) : DateTime.MinValue;
                DateTime now = DateTime.UtcNow;
                // 리셋 시각이 지났으면 새 구간이 시작된 거예요
                r.Five = (f >= 0 && r.FiveReset != DateTime.MinValue && now > r.FiveReset) ? 0 : f;
                r.Week = (w >= 0 && r.WeekReset != DateTime.MinValue && now > r.WeekReset) ? 0 : w;
                if (r.Five < 0 && r.Week < 0) return null;
                r.Stale = (now - saved).TotalMinutes > 20;
                r.Saved = saved;
                r.Note = "Claude Code 데이터 · " + saved.ToLocalTime().ToString("HH:mm") + " 기준";
                return r;
            }
            catch { return null; }
        }
    }

    // ------------------------------------------------------------------ Windows Credential Manager (new Claude Code login storage)
    static class CredMan
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CREDENTIAL
        {
            public uint Flags;
            public uint Type;
            public string TargetName;
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredEnumerate(string filter, uint flags, out uint count, out IntPtr credentials);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern void CredFree(IntPtr buffer);

        static string Decode(byte[] b)
        {
            if (b == null || b.Length == 0) return "";
            string t = Encoding.UTF8.GetString(b).Trim('\0', '\uFEFF', ' ', '\r', '\n');
            if (!t.StartsWith("{"))
            {
                string u = Encoding.Unicode.GetString(b).Trim('\0', '\uFEFF', ' ', '\r', '\n');
                if (u.StartsWith("{")) return u;
            }
            if (t.IndexOf('\0') >= 0) t = t.Replace("\0", "");
            return t;
        }

        // "Claude Code" 로 시작하는 자격 증명 항목들: (이름, 내용)
        public static List<KeyValuePair<string, string>> ReadAll()
        {
            List<KeyValuePair<string, string>> res = new List<KeyValuePair<string, string>>();
            Dictionary<string, bool> seen = new Dictionary<string, bool>();
            string[] filters = { "Claude Code*", "claude*" };
            foreach (string f in filters)
            {
                try
                {
                    uint count; IntPtr arr;
                    if (!CredEnumerate(f, 0, out count, out arr)) continue;
                    try
                    {
                        for (int i = 0; i < (int)count; i++)
                        {
                            IntPtr cp = Marshal.ReadIntPtr(arr, i * IntPtr.Size);
                            CREDENTIAL c = (CREDENTIAL)Marshal.PtrToStructure(cp, typeof(CREDENTIAL));
                            string name = c.TargetName ?? "";
                            if (seen.ContainsKey(name)) continue;
                            seen[name] = true;
                            byte[] blob = new byte[c.CredentialBlobSize];
                            if (c.CredentialBlobSize > 0 && c.CredentialBlob != IntPtr.Zero)
                                Marshal.Copy(c.CredentialBlob, blob, 0, blob.Length);
                            res.Add(new KeyValuePair<string, string>(name, Decode(blob)));
                        }
                    }
                    finally { CredFree(arr); }
                }
                catch { }
            }
            return res;
        }
    }

    static class TokenRefresher
    {
        public static string FindClaude()
        {
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string c1 = Path.Combine(up, @".local\bin\claude.exe");
            if (File.Exists(c1)) return c1;
            string path = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(path))
            {
                foreach (string dir in path.Split(';'))
                {
                    string d = dir.Trim();
                    if (d.Length == 0) continue;
                    try
                    {
                        string a = Path.Combine(d, "claude.exe");
                        if (File.Exists(a)) return a;
                        string b = Path.Combine(d, "claude.cmd");
                        if (File.Exists(b)) return b;
                    }
                    catch { }
                }
            }
            return null;
        }

        static int RunOnce(string claude, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                bool viaCmd = claude.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || claude.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                if (viaCmd) { psi.FileName = "cmd.exe"; psi.Arguments = "/s /c \"\"" + claude + "\" " + args + "\""; }
                else { psi.FileName = claude; psi.Arguments = args; }
                psi.WorkingDirectory = Path.GetTempPath();
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.OutputDataReceived += delegate(object so, DataReceivedEventArgs ev) { };
                    p.ErrorDataReceived += delegate(object so, DataReceivedEventArgs ev) { };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    try { p.StandardInput.Close(); } catch { }
                    if (!p.WaitForExit(90000))
                    {
                        try { p.Kill(); } catch { }
                        return -1;
                    }
                    return p.ExitCode;
                }
            }
            catch { return -2; }
        }

        public static string CaptureFull(string args, int timeoutMs)
        {
            string e;
            return CaptureFull(args, timeoutMs, out e);
        }

        public static string CaptureFull(string args, int timeoutMs, out string errText)
        {
            errText = "";
            string claude = FindClaude();
            if (claude == null) { errText = "claude 프로그램을 찾지 못했어요"; return ""; }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                bool viaCmd = claude.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || claude.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                if (viaCmd) { psi.FileName = "cmd.exe"; psi.Arguments = "/s /c \"\"" + claude + "\" " + args + "\""; }
                else { psi.FileName = claude; psi.Arguments = args; }
                psi.WorkingDirectory = Path.GetTempPath();
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                StringBuilder sb = new StringBuilder();
                StringBuilder eb = new StringBuilder();
                using (Process p = Process.Start(psi))
                {
                    p.OutputDataReceived += delegate(object so, DataReceivedEventArgs ev) { if (ev.Data != null) lock (sb) { if (sb.Length < 2000000) sb.AppendLine(ev.Data); } };
                    p.ErrorDataReceived += delegate(object so, DataReceivedEventArgs ev) { if (ev.Data != null) lock (eb) { if (eb.Length < 4000) eb.AppendLine(ev.Data); } };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    try { p.StandardInput.Close(); } catch { }
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        errText = "(시간 초과) ";
                    }
                    else p.WaitForExit();
                }
                lock (eb) errText += eb.ToString().Trim();
                lock (sb) return sb.ToString();
            }
            catch (Exception ex) { errText = "실행 오류: " + ex.Message; return ""; }
        }

        // claude 를 실행해 화면에 나오는 글자를 돌려받아요 (로그인 상태 확인용)
        public static string Capture(string args, int timeoutMs)
        {
            string claude = FindClaude();
            if (claude == null) return "claude 프로그램을 찾지 못했어요";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                bool viaCmd = claude.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || claude.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                if (viaCmd) { psi.FileName = "cmd.exe"; psi.Arguments = "/s /c \"\"" + claude + "\" " + args + "\""; }
                else { psi.FileName = claude; psi.Arguments = args; }
                psi.WorkingDirectory = Path.GetTempPath();
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                StringBuilder sb = new StringBuilder();
                using (Process p = Process.Start(psi))
                {
                    p.OutputDataReceived += delegate(object so, DataReceivedEventArgs ev) { if (ev.Data != null) lock (sb) sb.AppendLine(ev.Data); };
                    p.ErrorDataReceived += delegate(object so, DataReceivedEventArgs ev) { if (ev.Data != null) lock (sb) sb.AppendLine(ev.Data); };
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    try { p.StandardInput.Close(); } catch { }
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        return "(시간 초과)";
                    }
                    p.WaitForExit();
                }
                string t;
                lock (sb) t = sb.ToString().Trim();
                if (t.Length > 600) t = t.Substring(0, 600) + "...";
                return t.Length == 0 ? "(출력 없음)" : t;
            }
            catch (Exception ex) { return "실행 오류: " + ex.Message; }
        }

        // 아주 짧은 요청을 한 번 보내면 Claude Code가 스스로 로그인 토큰을 갱신해요.
        public static bool Run(out string msg)
        {
            msg = "";
            string claude = FindClaude();
            if (claude == null) { msg = "claude 프로그램을 찾지 못했어요. Claude Code가 설치돼 있는지 확인해 주세요"; return false; }
            if (RunOnce(claude, "-p \".\" --model haiku") == 0) return true;
            if (RunOnce(claude, "-p \".\"") == 0) return true;
            msg = "갱신하지 못했어요. 터미널에서 claude 를 실행해 다시 로그인해 주세요";
            return false;
        }
    }

    // ------------------------------------------------------------------ app info / paths
    static class AppInfo
    {
        public const int AppVersion = 12;

        public static string DataDir()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClaudeGauge");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        public static string AppDir() { return Path.GetDirectoryName(Application.ExecutablePath); }
    }

    // ------------------------------------------------------------------ self update
    static class Updater
    {
        public static string NormalizeUrl(string u)
        {
            if (u == null) return "";
            u = u.Trim();
            if (u.Length == 0) return "";
            string gh = "https://github.com/";
            if (u.StartsWith(gh, StringComparison.OrdinalIgnoreCase))
            {
                string rest = u.Substring(gh.Length).Trim('/');
                string[] parts = rest.Split('/');
                if (parts.Length >= 2)
                {
                    string repo = parts[1];
                    if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo.Substring(0, repo.Length - 4);
                    return "https://raw.githubusercontent.com/" + parts[0] + "/" + repo + "/main/";
                }
            }
            if (!u.EndsWith("/")) u += "/";
            return u;
        }

        static void Log(string s)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppInfo.DataDir(), "update.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + s + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        static string FindCsc()
        {
            string win = Environment.GetEnvironmentVariable("WINDIR");
            if (string.IsNullOrEmpty(win)) win = @"C:\Windows";
            string a = Path.Combine(win, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
            if (File.Exists(a)) return a;
            string b = Path.Combine(win, @"Microsoft.NET\Framework\v4.0.30319\csc.exe");
            if (File.Exists(b)) return b;
            return null;
        }

        // 0 = up to date, 1 = installed (restart needed), -1 = temporary failure, -2 = this version failed
        public static int CheckAndApply(string baseUrl, int failedVersion, out int newVersion, out string msg)
        {
            newVersion = 0;
            msg = "";
            string b = NormalizeUrl(baseUrl);
            if (b.Length == 0) { msg = "업데이트 주소가 없어요"; return -1; }
            if (!b.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { msg = "주소는 https:// 로 시작해야 해요"; return -1; }

            Dictionary<string, string> h = new Dictionary<string, string>();
            Http v = Fetcher.Send("GET", b + "version.txt", h, null);
            if (v.Error != null) { msg = "업데이트 서버에 연결하지 못했어요"; return -1; }
            if (v.Status != 200) { msg = "version.txt 를 찾지 못했어요 (" + v.Status + ")"; return -1; }
            string first = v.Body.Trim();
            int nl = first.IndexOfAny(new char[] { '\r', '\n' });
            if (nl > 0) first = first.Substring(0, nl).Trim();
            int ver;
            if (!int.TryParse(first, out ver)) { msg = "version.txt 형식이 올바르지 않아요"; return -1; }
            newVersion = ver;
            if (ver <= AppInfo.AppVersion) return 0;
            if (ver == failedVersion) { msg = "v" + ver + " 설치에 실패한 적이 있어 건너뛰어요"; return 0; }

            Http s = Fetcher.Send("GET", b + "ClaudeGauge.cs", h, null);
            if (s.Error != null || s.Status != 200) { msg = "새 버전 파일을 받지 못했어요"; return -1; }
            string src = s.Body;
            if (src.Length < 20000 || src.Length > 3000000 ||
                src.IndexOf("namespace ClaudeGaugeApp", StringComparison.Ordinal) < 0)
            { msg = "받은 파일이 올바르지 않아요"; return -2; }
            Match m = Regex.Match(src, @"AppVersion\s*=\s*(\d+)\s*;");
            if (!m.Success || m.Groups[1].Value != ver.ToString())
            { msg = "받은 파일의 버전이 version.txt 와 달라요"; return -2; }

            string csc = FindCsc();
            if (csc == null) { msg = ".NET 컴파일러를 찾지 못했어요"; return -2; }
            string work = Path.Combine(AppInfo.DataDir(), "update");
            try { Directory.CreateDirectory(work); } catch { }
            string srcPath = Path.Combine(work, "ClaudeGauge.cs");
            string outPath = Path.Combine(work, "ClaudeGauge.new.exe");
            try
            {
                if (File.Exists(outPath)) File.Delete(outPath);
                File.WriteAllText(srcPath, src, new UTF8Encoding(true));
            }
            catch (Exception ex1) { msg = "임시 파일을 쓰지 못했어요"; Log(ex1.ToString()); return -1; }

            string ico = Path.Combine(AppInfo.AppDir(), "ClaudeGauge.ico");
            string args = "/nologo /target:winexe /optimize+ /codepage:65001 " +
                          (File.Exists(ico) ? "/win32icon:\"" + ico + "\" " : "") +
                          "/out:\"" + outPath + "\" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Security.dll \"" + srcPath + "\"";
            string output = "";
            int code = -1;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(csc, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                using (Process p = Process.Start(psi))
                {
                    output = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(120000))
                    {
                        try { p.Kill(); } catch { }
                        msg = "빌드가 너무 오래 걸려서 멈췄어요";
                        return -1;
                    }
                    code = p.ExitCode;
                }
            }
            catch (Exception ex2) { msg = "빌드를 시작하지 못했어요"; Log(ex2.ToString()); return -1; }
            if (code != 0 || !File.Exists(outPath))
            {
                Log("build failed for v" + ver + ":\r\n" + output);
                msg = "새 버전 빌드에 실패했어요 (update.log 참고)";
                return -2;
            }

            string exe = Application.ExecutablePath;
            string oldPath = Path.Combine(AppInfo.AppDir(), "ClaudeGauge.old.exe");
            try
            {
                if (File.Exists(oldPath)) File.Delete(oldPath);
                File.Move(exe, oldPath);
            }
            catch (Exception ex3) { Log(ex3.ToString()); msg = "실행 파일을 교체하지 못했어요"; return -1; }
            try
            {
                File.Move(outPath, exe);
            }
            catch (Exception ex4)
            {
                Log(ex4.ToString());
                try { File.Move(oldPath, exe); } catch { }
                msg = "새 실행 파일을 넣지 못했어요";
                return -1;
            }
            try { File.Copy(srcPath, Path.Combine(AppInfo.AppDir(), "ClaudeGauge.cs"), true); } catch { }
            Log("updated to v" + ver);
            msg = "v" + ver + " 설치 완료";
            return 1;
        }
    }

    // ------------------------------------------------------------------ main window
    class GaugeForm : Form
    {
        const float GW = 230f, CW = 150f, DH = 240f, PAD = 10f;

        Settings st;
        float dpiFactor = 1f;
        DateTime startTime = DateTime.UtcNow;

        // data
        bool subHave; bool subStale; string subMsg = ""; string plan = "";
        double fiveUsed = -1, weekUsed = -1;
        DateTime fiveReset = DateTime.MinValue, weekReset = DateTime.MinValue;
        DateTime subUpdated = DateTime.MinValue;
        bool apiHave; string apiMsg = "";
        long reqRem = -1, reqLim = -1, tokRem = -1, tokLim = -1;

        // animation
        double curFive = 0, curWeek = 0;

        // scheduling
        bool subBusy, apiBusy;
        DateTime nextSub = DateTime.MinValue, nextApi = DateTime.MinValue, lastSubStart = DateTime.MinValue;
        bool clickThrough;
        bool hotkeysOk = true;
        bool hasKey;
        bool updBusy, oldCleaned;
        DateTime nextUpd = DateTime.UtcNow.AddSeconds(30);
        string lastLog;
        ToolStripMenuItem miAutoUpd, miAutoRenew, miProbe;
        bool renewBusy;
        DateTime lastAutoRenew = DateTime.MinValue;

        // ui
        NotifyIcon notify;
        ContextMenuStrip menu;
        System.Windows.Forms.Timer animTimer, secTimer;
        Font fBig, fMid, fSm, fXs, fTick, fBrand, fClock;
        StringFormat sf, sfWrap;
        CultureInfo ko = CultureInfo.GetCultureInfo("ko-KR");

        ToolStripMenuItem miTop, miLock, miClick, miAuto, miFive, miWeek, miApi, miHide;
        List<KeyValuePair<ToolStripMenuItem, double>> sizeItems = new List<KeyValuePair<ToolStripMenuItem, double>>();
        List<KeyValuePair<ToolStripMenuItem, double>> opacItems = new List<KeyValuePair<ToolStripMenuItem, double>>();
        List<KeyValuePair<ToolStripMenuItem, double>> intItems = new List<KeyValuePair<ToolStripMenuItem, double>>();

        public GaugeForm()
        {
            st = Settings.Load();
            Fetcher.ProbeEnabled = st.Probe;
            using (Graphics g0 = Graphics.FromHwnd(IntPtr.Zero)) dpiFactor = g0.DpiX / 96f;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Text = "Claude 잔여량";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            fBig = new Font("Segoe UI Semibold", 27f, FontStyle.Regular, GraphicsUnit.Pixel);
            fMid = new Font("Malgun Gothic", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
            fSm = new Font("Malgun Gothic", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            fXs = new Font("Malgun Gothic", 9.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            fTick = new Font("Malgun Gothic", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
            fBrand = new Font("Segoe UI Semibold", 15f, FontStyle.Regular, GraphicsUnit.Pixel);
            fClock = new Font("Segoe UI Semibold", 30f, FontStyle.Regular, GraphicsUnit.Pixel);
            sf = new StringFormat(StringFormat.GenericTypographic);
            sf.LineAlignment = StringAlignment.Center;
            sfWrap = new StringFormat();
            sfWrap.Alignment = StringAlignment.Center;
            sfWrap.LineAlignment = StringAlignment.Near;
            sfWrap.Trimming = StringTrimming.EllipsisWord;

            TopMost = st.TopMost;
            Opacity = Math.Min(0.99, st.OpacityPct / 100.0);
            ApplyLayout();

            Screen primary = Screen.PrimaryScreen;
            bool onScreen = false;
            if (st.X != int.MinValue && st.Y != int.MinValue)
            {
                Rectangle r = new Rectangle(st.X, st.Y, Width, Height);
                foreach (Screen sc in Screen.AllScreens) if (sc.WorkingArea.IntersectsWith(r)) onScreen = true;
            }
            if (onScreen) Location = new Point(st.X, st.Y);
            else PlaceCorner(1, primary);

            BuildMenu();
            ContextMenuStrip = menu;

            notify = new NotifyIcon();
            try { notify.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { notify.Icon = SystemIcons.Application; }
            notify.Text = "Claude 잔여량";
            notify.ContextMenuStrip = menu;
            notify.DoubleClick += delegate { ToggleVisible(); };
            notify.Visible = true;
            notify.BalloonTipClicked += delegate { OpenLastLog(); };
            if (Program.JustUpdated)
            {
                try { notify.ShowBalloonTip(4000, "Claude 잔여량", "v" + AppInfo.AppVersion + " 로 업데이트됐어요", ToolTipIcon.Info); } catch { }
            }

            animTimer = new System.Windows.Forms.Timer();
            animTimer.Interval = 33;
            animTimer.Tick += OnAnim;
            animTimer.Start();
            secTimer = new System.Windows.Forms.Timer();
            secTimer.Interval = 1000;
            secTimer.Tick += OnSec;
            secTimer.Start();
        }

        // ---------- window behaviour ----------
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            uint m = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT;
            hotkeysOk = Native.RegisterHotKey(Handle, 1, m, (uint)Keys.G);
            Native.RegisterHotKey(Handle, 2, m, (uint)Keys.C);
            Native.RegisterHotKey(Handle, 3, m, (uint)Keys.R);
            ApplyExStyle();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            Native.UnregisterHotKey(Handle, 1);
            Native.UnregisterHotKey(Handle, 2);
            Native.UnregisterHotKey(Handle, 3);
            Native.UnregisterHotKey(Handle, 4);
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == 1) ToggleVisible();
                else if (id == 2) SetClickThrough(!clickThrough);
                else if (id == 3) RefreshNow();
                return;
            }
            base.WndProc(ref m);
        }

        void ApplyExStyle()
        {
            if (!IsHandleCreated) return;
            int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            if (clickThrough) ex |= (Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED);
            else ex &= ~Native.WS_EX_TRANSPARENT;
            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && !st.Locked)
            {
                Native.ReleaseCapture();
                Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
                st.X = Left; st.Y = Top; st.Save();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((Control.ModifierKeys & Keys.Control) == Keys.Control)
                SetScale(Math.Max(0.35, Math.Min(2.0, st.Scale + (e.Delta > 0 ? 0.05 : -0.05))));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            st.X = Left; st.Y = Top; st.Save();
            if (notify != null) { notify.Visible = false; notify.Dispose(); }
            base.OnFormClosing(e);
        }

        void ToggleVisible()
        {
            if (Visible) Hide(); else Show();
        }

        void SetClickThrough(bool on)
        {
            clickThrough = on;
            ApplyExStyle();
            Invalidate();
            try
            {
                if (on) notify.ShowBalloonTip(3000, "Claude 잔여량",
                    "클릭 통과 모드가 켜졌어요. 끄려면 Ctrl+Alt+C 또는 트레이 아이콘 우클릭 메뉴를 쓰세요.", ToolTipIcon.Info);
            }
            catch { }
        }

        float ActualScale() { return (float)(st.Scale * dpiFactor); }

        float DesignWidth()
        {
            float w = PAD * 2 + CW;
            if (st.ShowFive) w += GW;
            if (st.ShowWeek) w += GW;
            return w;
        }

        void ApplyLayout()
        {
            float s = ActualScale();
            int w = (int)Math.Round(DesignWidth() * s);
            int h = (int)Math.Round(DH * s);
            Size = new Size(w, h);
            using (GraphicsPath gp = RoundPath(new RectangleF(0, 0, w, h), 20f * s))
            {
                Region old = Region;
                Region = new Region(gp);
                if (old != null) old.Dispose();
            }
            Invalidate();
        }

        void PlaceCorner(int c, Screen sc)
        {
            Rectangle wa = sc.WorkingArea;
            int m = 14;
            int x = wa.Left + m, y = wa.Top + m;
            if (c == 1 || c == 3) x = wa.Right - Width - m;
            if (c == 2 || c == 3) y = wa.Bottom - Height - m;
            if (c == 4) { x = wa.Left + (wa.Width - Width) / 2; y = wa.Top + (wa.Height - Height) / 2; }
            Location = new Point(x, y);
            st.X = x; st.Y = y;
        }

        void SetScale(double v)
        {
            st.Scale = v;
            ApplyLayout();
            st.Save();
        }

        void SetOpacity(int pct)
        {
            st.OpacityPct = pct;
            Opacity = Math.Min(0.99, pct / 100.0);
            ApplyExStyle();
            st.Save();
        }

        // ---------- menu ----------
        ToolStripMenuItem MI(string text, EventHandler h)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(text);
            if (h != null) i.Click += h;
            return i;
        }

        void BuildMenu()
        {
            menu = new ContextMenuStrip();
            menu.Items.Add(MI("지금 새로고침  (Ctrl+Alt+R)", delegate { RefreshNow(); }));
            menu.Items.Add(MI("로그인 갱신  (Claude Code를 한 번 실행)", delegate { StartTokenRefresh(true); }));
            miAutoRenew = MI("만료되면 자동으로 갱신", delegate { st.AutoRenew = !st.AutoRenew; st.Save(); });
            menu.Items.Add(miAutoRenew);
            miProbe = MI("Claude Code로 사용량 자동 확인 (10분마다, 토큰 소량 사용)", delegate { st.Probe = !st.Probe; Fetcher.ProbeEnabled = st.Probe; st.Save(); nextSub = DateTime.MinValue; });
            menu.Items.Add(miProbe);
            menu.Items.Add(MI("상태줄 연결 (실시간 값, 선택)...", delegate { InstallStatusLine(); }));
            menu.Items.Add(MI("로그인 상태 진단 (시험 실행 포함, 최대 2분)...", delegate { StartDiagnose(); }));
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem show = new ToolStripMenuItem("표시 항목");
            miFive = MI("5시간 한도 게이지", delegate { st.ShowFive = !st.ShowFive; ApplyLayout(); st.Save(); });
            miWeek = MI("주간 한도 게이지", delegate { st.ShowWeek = !st.ShowWeek; ApplyLayout(); st.Save(); });
            miApi = MI("API rate limit 패널", delegate { st.ShowApi = !st.ShowApi; nextApi = DateTime.MinValue; Invalidate(); st.Save(); });
            show.DropDownItems.Add(miFive);
            show.DropDownItems.Add(miWeek);
            show.DropDownItems.Add(miApi);
            menu.Items.Add(show);

            ToolStripMenuItem size = new ToolStripMenuItem("크기");
            double[] sv = { 0.5, 0.75, 1.0, 1.3 };
            string[] sn = { "작게", "보통", "크게", "아주 크게" };
            for (int i = 0; i < sv.Length; i++)
            {
                double val = sv[i];
                ToolStripMenuItem it = MI(sn[i], delegate { SetScale(val); });
                size.DropDownItems.Add(it);
                sizeItems.Add(new KeyValuePair<ToolStripMenuItem, double>(it, val));
            }
            ToolStripMenuItem hint = MI("Ctrl + 마우스 휠로 미세 조절", null);
            hint.Enabled = false;
            size.DropDownItems.Add(new ToolStripSeparator());
            size.DropDownItems.Add(hint);
            menu.Items.Add(size);

            ToolStripMenuItem op = new ToolStripMenuItem("투명도");
            int[] ov = { 100, 90, 80, 70, 60, 50, 40, 30 };
            for (int i = 0; i < ov.Length; i++)
            {
                int val = ov[i];
                ToolStripMenuItem it = MI(val + "%", delegate { SetOpacity(val); });
                op.DropDownItems.Add(it);
                opacItems.Add(new KeyValuePair<ToolStripMenuItem, double>(it, val));
            }
            menu.Items.Add(op);

            ToolStripMenuItem pos = new ToolStripMenuItem("위치");
            string[] pn = { "왼쪽 위", "오른쪽 위", "왼쪽 아래", "오른쪽 아래", "화면 중앙" };
            for (int i = 0; i < pn.Length; i++)
            {
                int c = i;
                pos.DropDownItems.Add(MI(pn[i], delegate
                {
                    Screen sc = IsHandleCreated ? Screen.FromControl(this) : Screen.PrimaryScreen;
                    PlaceCorner(c, sc);
                    st.Save();
                }));
            }
            pos.DropDownItems.Add(new ToolStripSeparator());
            miLock = MI("위치 잠금 (드래그 방지)", delegate { st.Locked = !st.Locked; st.Save(); Invalidate(); });
            pos.DropDownItems.Add(miLock);
            menu.Items.Add(pos);

            miTop = MI("항상 위에 표시", delegate { st.TopMost = !st.TopMost; TopMost = st.TopMost; st.Save(); });
            menu.Items.Add(miTop);
            miClick = MI("클릭 통과 모드  (Ctrl+Alt+C)", delegate { SetClickThrough(!clickThrough); });
            menu.Items.Add(miClick);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem iv = new ToolStripMenuItem("갱신 주기");
            int[] iu = { 30, 60, 120, 300 };
            string[] iname = { "30초", "1분", "2분", "5분" };
            for (int i = 0; i < iu.Length; i++)
            {
                int val = iu[i];
                ToolStripMenuItem it = MI(iname[i], delegate { st.IntervalSec = val; nextSub = DateTime.MinValue; st.Save(); });
                iv.DropDownItems.Add(it);
                intItems.Add(new KeyValuePair<ToolStripMenuItem, double>(it, val));
            }
            menu.Items.Add(iv);

            ToolStripMenuItem upd = new ToolStripMenuItem("업데이트");
            miAutoUpd = MI("자동 업데이트 (6시간마다 확인)", delegate { st.AutoUpdate = !st.AutoUpdate; st.Save(); });
            upd.DropDownItems.Add(miAutoUpd);
            upd.DropDownItems.Add(MI("지금 업데이트 확인", delegate { StartUpdateCheck(true); }));
            upd.DropDownItems.Add(MI("업데이트 주소 설정...", delegate { EditUpdateUrl(); }));
            upd.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem verItem = MI("현재 버전: v" + AppInfo.AppVersion, null);
            verItem.Enabled = false;
            upd.DropDownItems.Add(verItem);
            menu.Items.Add(upd);

            menu.Items.Add(MI("API 키 설정...", delegate { EditApiKey(); }));
            miAuto = MI("Windows 시작 시 자동 실행", delegate { SetAutoStart(!GetAutoStart()); });
            menu.Items.Add(miAuto);
            menu.Items.Add(new ToolStripSeparator());
            miHide = MI("숨기기  (Ctrl+Alt+G)", delegate { ToggleVisible(); });
            menu.Items.Add(miHide);
            menu.Items.Add(MI("종료", delegate { Close(); }));

            menu.Opening += delegate
            {
                miFive.Checked = st.ShowFive;
                miWeek.Checked = st.ShowWeek;
                miApi.Checked = st.ShowApi;
                miLock.Checked = st.Locked;
                miTop.Checked = st.TopMost;
                miClick.Checked = clickThrough;
                miAuto.Checked = GetAutoStart();
                miAutoUpd.Checked = st.AutoUpdate;
                miAutoRenew.Checked = st.AutoRenew;
                miProbe.Checked = st.Probe;
                miHide.Text = Visible ? "숨기기  (Ctrl+Alt+G)" : "보이기  (Ctrl+Alt+G)";
                foreach (KeyValuePair<ToolStripMenuItem, double> kv in sizeItems) kv.Key.Checked = Math.Abs(kv.Value - st.Scale) < 0.02;
                foreach (KeyValuePair<ToolStripMenuItem, double> kv in opacItems) kv.Key.Checked = (int)kv.Value == st.OpacityPct;
                foreach (KeyValuePair<ToolStripMenuItem, double> kv in intItems) kv.Key.Checked = (int)kv.Value == st.IntervalSec;
            };
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        bool GetAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                    return k != null && k.GetValue("ClaudeGauge") != null;
            }
            catch { return false; }
        }

        void SetAutoStart(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (on) k.SetValue("ClaudeGauge", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("ClaudeGauge", false);
                }
            }
            catch { }
        }

        // ---------- notifications / updates ----------
        public void Notify(string title, string text, string logPath)
        {
            lastLog = logPath;
            try
            {
                notify.ShowBalloonTip(5000, title, text.Length > 120 ? text.Substring(0, 120) + "..." : text, ToolTipIcon.Info);
            }
            catch { }
        }

        public void NotifyRunDone(string label, int code, string log)
        {
            Post(delegate
            {
                Notify(code == 0 ? "Claude 작업 완료" : "Claude 작업 종료 (코드 " + code + ")", label + "  (눌러서 로그 보기)", log);
            });
        }

        void OpenLastLog()
        {
            if (lastLog == null) return;
            try
            {
                if (File.Exists(lastLog)) Process.Start("notepad.exe", "\"" + lastLog + "\"");
            }
            catch { }
        }

        void StartUpdateCheck(bool manual)
        {
            if (updBusy) return;
            if (st.UpdateUrl.Length == 0)
            {
                if (manual) Notify("업데이트", "업데이트 주소가 아직 없어요. 우클릭 > 업데이트 > 업데이트 주소 설정", null);
                return;
            }
            updBusy = true;
            nextUpd = DateTime.UtcNow.AddHours(6);
            string url = st.UpdateUrl;
            int failed = st.FailedVersion;
            ThreadPool.QueueUserWorkItem(delegate
            {
                int nv;
                string msg;
                int res = Updater.CheckAndApply(url, failed, out nv, out msg);
                Post(delegate { OnUpdateResult(res, nv, msg, manual); });
            });
        }

        void OnUpdateResult(int res, int nv, string msg, bool manual)
        {
            updBusy = false;
            if (res == 1) { RestartApp(); return; }
            if (res == -2)
            {
                st.FailedVersion = nv;
                st.Save();
                Notify("업데이트 실패", msg, null);
                return;
            }
            if (manual) Notify("업데이트", msg.Length > 0 ? msg : "최신 버전이에요 (v" + AppInfo.AppVersion + ")", null);
        }

        void RestartApp()
        {
            try
            {
                string exe = Application.ExecutablePath;
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & start \"\" \"" + exe + "\" --updated");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
            }
            catch { return; }
            Close();
        }

        static string PromptText(string title, string msg, string current)
        {
            string res = null;
            using (Form f = new Form())
            {
                f.Text = title;
                f.Font = new Font("Malgun Gothic", 9f);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.MaximizeBox = false; f.MinimizeBox = false;
                f.TopMost = true;
                f.ClientSize = new Size(500, 270);
                Label lb = new Label();
                lb.Left = 14; lb.Top = 12; lb.Width = 472; lb.Height = 150;
                lb.Text = msg;
                TextBox tb = new TextBox();
                tb.Left = 14; tb.Top = 172; tb.Width = 472;
                tb.Text = current;
                Button ok = new Button();
                ok.Text = "저장"; ok.Left = 304; ok.Top = 222; ok.Width = 84; ok.DialogResult = DialogResult.OK;
                Button cancel = new Button();
                cancel.Text = "취소"; cancel.Left = 402; cancel.Top = 222; cancel.Width = 84; cancel.DialogResult = DialogResult.Cancel;
                f.Controls.Add(lb); f.Controls.Add(tb); f.Controls.Add(ok); f.Controls.Add(cancel);
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog() == DialogResult.OK) res = tb.Text.Trim();
            }
            return res;
        }

        void EditUpdateUrl()
        {
            string res = PromptText("업데이트 주소 설정",
                "새 버전을 받아올 GitHub 저장소 주소를 입력하세요.\r\n" +
                "예: https://github.com/내아이디/claude-gauge\r\n\r\n" +
                "• 이 주소의 프로그램 코드를 내려받아 이 PC에서 실행하게 돼요.\r\n" +
                "• 반드시 본인이 직접 관리하는 저장소 주소만 입력하세요.\r\n" +
                "• 비워 두고 저장하면 기본 주소로 돌아가요. 끄려면 업데이트 메뉴에서 자동 업데이트 체크를 해제하세요.", st.UpdateUrl);
            if (res == null) return;
            string norm = Updater.NormalizeUrl(res);
            if (norm.Length > 0 && !norm.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("주소는 https:// 로 시작해야 해요.", "업데이트 주소");
                return;
            }
            if (norm.Length > 0) st.UpdateUrl = norm;
            st.FailedVersion = 0;
            st.Save();
            if (norm.Length > 0) StartUpdateCheck(true);
        }

        // ---------- API key ----------
        string GetApiKey()
        {
            string k = "";
            if (!string.IsNullOrEmpty(st.ApiKeyEnc))
            {
                try
                {
                    byte[] raw = ProtectedData.Unprotect(Convert.FromBase64String(st.ApiKeyEnc), null, DataProtectionScope.CurrentUser);
                    k = Encoding.UTF8.GetString(raw);
                }
                catch { k = ""; }
            }
            if (string.IsNullOrEmpty(k))
            {
                string e = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
                if (!string.IsNullOrEmpty(e)) k = e.Trim();
            }
            return k;
        }

        void EditApiKey()
        {
            string res = null;
            using (Form f = new Form())
            {
                f.Text = "Anthropic API 키 설정";
                f.Font = new Font("Malgun Gothic", 9f);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.MaximizeBox = false; f.MinimizeBox = false;
                f.TopMost = true;
                f.ClientSize = new Size(450, 200);
                Label lb = new Label();
                lb.Left = 14; lb.Top = 12; lb.Width = 422; lb.Height = 90;
                lb.Text = "rate limit 잔여량(요청/토큰)을 보려면 Anthropic API 키(sk-ant-...)를 입력하세요.\r\n" +
                          "• 이 PC의 Windows 계정으로만 풀 수 있게 암호화해서 저장해요.\r\n" +
                          "• 1분마다 아주 작은 요청(약 1토큰)을 보내 응답 헤더를 읽어요.\r\n" +
                          "• 비워 두고 저장하면 키가 삭제돼요.";
                TextBox tb = new TextBox();
                tb.Left = 14; tb.Top = 112; tb.Width = 422; tb.UseSystemPasswordChar = true;
                Button ok = new Button();
                ok.Text = "저장"; ok.Left = 256; ok.Top = 156; ok.Width = 84; ok.DialogResult = DialogResult.OK;
                Button cancel = new Button();
                cancel.Text = "취소"; cancel.Left = 352; cancel.Top = 156; cancel.Width = 84; cancel.DialogResult = DialogResult.Cancel;
                f.Controls.Add(lb); f.Controls.Add(tb); f.Controls.Add(ok); f.Controls.Add(cancel);
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog() == DialogResult.OK) res = tb.Text.Trim();
            }
            if (res == null) return;
            if (res.Length == 0) st.ApiKeyEnc = "";
            else
            {
                try
                {
                    byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(res), null, DataProtectionScope.CurrentUser);
                    st.ApiKeyEnc = Convert.ToBase64String(enc);
                }
                catch { st.ApiKeyEnc = ""; }
            }
            st.ShowApi = true;
            apiHave = false; apiMsg = "";
            nextApi = DateTime.MinValue;
            st.Save();
            Invalidate();
        }

        // ---------- polling ----------
        void RefreshNow()
        {
            nextSub = DateTime.MinValue;
            nextApi = DateTime.MinValue;
            OnSec(null, EventArgs.Empty);
        }

        void OnSec(object sender, EventArgs e)
        {
            DateTime now = DateTime.UtcNow;
            if (!subBusy)
            {
                bool resetPassed = (fiveReset != DateTime.MinValue && now > fiveReset.AddSeconds(3)) ||
                                   (weekReset != DateTime.MinValue && now > weekReset.AddSeconds(3));
                if (now >= nextSub || (resetPassed && (now - lastSubStart).TotalSeconds > 45)) StartSub();
            }
            string k = GetApiKey();
            hasKey = !string.IsNullOrEmpty(k);
            if (st.ShowApi && !apiBusy && now >= nextApi)
            {
                if (hasKey) StartApi(k);
                else nextApi = now.AddSeconds(5);
            }
            if (st.AutoUpdate && st.UpdateUrl.Length > 0 && !updBusy && now >= nextUpd) StartUpdateCheck(false);
            if (!oldCleaned && (now - startTime).TotalSeconds > 10)
            {
                oldCleaned = true;
                try
                {
                    string op = Path.Combine(AppInfo.AppDir(), "ClaudeGauge.old.exe");
                    if (File.Exists(op)) File.Delete(op);
                }
                catch { }
            }
            Invalidate();
        }

        void InstallStatusLine()
        {
            string exe = Application.ExecutablePath.Replace('\\', '/');
            if (exe.IndexOf(' ') >= 0)
            {
                MessageBox.Show("프로그램 경로에 공백이 있어서 자동 연결이 어려워요.\r\n공백 없는 폴더(예: C:\\ClaudeGauge)로 옮긴 뒤 다시 눌러 주세요.\r\n\r\n현재 위치: " + exe, "상태줄 연결");
                return;
            }
            string path = Path.Combine(Fetcher.ConfigDir(), "settings.json");
            string cur = "";
            try { if (File.Exists(path)) cur = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception ex) { MessageBox.Show("settings.json 을 읽지 못했어요: " + ex.Message, "상태줄 연결"); return; }
            string t = cur.Trim();
            if (t.IndexOf("--statusline") >= 0) { MessageBox.Show("이미 연결돼 있어요.\r\nClaude Code에서 대화를 한 번 주고받으면 값이 들어와요.", "상태줄 연결"); return; }
            if (t.IndexOf("\"statusLine\"") >= 0)
            {
                MessageBox.Show("settings.json 에 이미 다른 상태줄이 설정돼 있어요.\r\n기존 설정을 지키려고 덮어쓰지 않았어요.\r\n\r\n직접 바꾸려면 statusLine 의 command 를 아래로 바꾸세요:\r\n" + exe + " --statusline", "상태줄 연결");
                return;
            }
            string entry = "\"statusLine\": {\"type\": \"command\", \"command\": \"" + exe + " --statusline\"}";
            string result;
            if (t.Length == 0 || t == "{}") result = "{\r\n  " + entry + "\r\n}\r\n";
            else if (t.StartsWith("{"))
            {
                int i = cur.IndexOf('{');
                string rest = cur.Substring(i + 1);
                bool empty = rest.TrimStart().StartsWith("}");
                result = cur.Substring(0, i + 1) + "\r\n  " + entry + (empty ? "" : ",") + rest;
            }
            else { MessageBox.Show("settings.json 형식이 예상과 달라서 건드리지 않았어요.", "상태줄 연결"); return; }
            DialogResult dr = MessageBox.Show(
                "Claude Code 설정(settings.json)에 아래 한 줄을 추가할게요.\r\n\r\n" + entry +
                "\r\n\r\nClaude Code가 대화할 때마다 사용량 숫자를 이 앱에 넘겨줘요. 토큰은 쓰지 않아요.\r\n원래 파일은 settings.json.bak-gauge 로 백업해 둘게요.\r\n\r\n진행할까요?",
                "상태줄 연결", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dr != DialogResult.Yes) return;
            try
            {
                if (File.Exists(path)) File.Copy(path, path + ".bak-gauge", true);
                else Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, result, new UTF8Encoding(false));
                MessageBox.Show("연결했어요.\r\nClaude Code에서 대화를 한 번 주고받으면(이미 열려 있다면 새로 열기) 게이지에 값이 들어와요.", "상태줄 연결");
            }
            catch (Exception ex) { MessageBox.Show("저장하지 못했어요: " + ex.Message, "상태줄 연결"); }
        }

        void StartDiagnose()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                string info = Fetcher.Diagnose();
                string status = TokenRefresher.Capture("auth status", 20000);
                string probe = StatusBridge.ProbeReport();
                string text = "앱 버전: v" + AppInfo.AppVersion + "\r\n" + info + "\r\nclaude auth status:\r\n" + status + "\r\n\r\n사용량 확인 시험 실행:\r\n" + probe;
                Post(delegate
                {
                    try { Clipboard.SetText(text); } catch { }
                    MessageBox.Show(text + "\r\n(이 내용은 클립보드에 복사됐어요. 토큰 값은 들어 있지 않아요)", "로그인 상태 진단", MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
            });
        }

        void StartTokenRefresh(bool manual)
        {
            if (renewBusy) return;
            renewBusy = true;
            lastAutoRenew = DateTime.UtcNow;
            subMsg = "로그인 갱신 중... (최대 1분)";
            Invalidate();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg;
                bool ok = TokenRefresher.Run(out msg);
                Post(delegate
                {
                    renewBusy = false;
                    if (ok)
                    {
                        subMsg = "";
                        if (manual) Notify("로그인 갱신 완료", "게이지를 새로고침해요", null);
                        RefreshNow();
                    }
                    else
                    {
                        subMsg = msg;
                        Notify("로그인 갱신 실패", msg, null);
                    }
                    Invalidate();
                });
            });
        }

        void StartSub()
        {
            subBusy = true;
            lastSubStart = DateTime.UtcNow;
            nextSub = DateTime.UtcNow.AddSeconds(st.IntervalSec);
            ThreadPool.QueueUserWorkItem(delegate
            {
                SubResult r = Fetcher.FetchSub();
                Post(delegate { ApplySub(r); });
            });
        }

        void StartApi(string key)
        {
            apiBusy = true;
            nextApi = DateTime.UtcNow.AddSeconds(Math.Max(60, st.IntervalSec));
            ThreadPool.QueueUserWorkItem(delegate
            {
                ApiResult r = Fetcher.FetchApi(key);
                Post(delegate { ApplyApi(r); });
            });
        }

        void Post(Action a)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(a);
            }
            catch { }
        }

        void ApplySub(SubResult r)
        {
            subBusy = false;
            if (!string.IsNullOrEmpty(r.Plan)) plan = r.Plan;
            if (r.Ok)
            {
                subHave = true; subStale = r.Stale; subMsg = r.Note;
                fiveUsed = r.Five; weekUsed = r.Week;
                fiveReset = r.FiveReset; weekReset = r.WeekReset;
                subUpdated = DateTime.Now;
            }
            else
            {
                subStale = subHave;
                subMsg = renewBusy ? "로그인 갱신 중... (최대 1분)" : r.Msg;
                if (r.Backoff) nextSub = DateTime.UtcNow.AddSeconds(300);
                if (r.Expired && st.AutoRenew && !renewBusy && (DateTime.UtcNow - lastAutoRenew).TotalMinutes > 30)
                    StartTokenRefresh(false);
            }
            Invalidate();
        }

        void ApplyApi(ApiResult r)
        {
            apiBusy = false;
            if (r.Ok)
            {
                apiHave = true; apiMsg = "";
                reqRem = r.ReqRem; reqLim = r.ReqLim; tokRem = r.TokRem; tokLim = r.TokLim;
            }
            else apiMsg = r.Msg;
            Invalidate();
        }

        // ---------- animation ----------
        static bool Approach(ref double cur, double target)
        {
            double d = target - cur;
            if (Math.Abs(d) < 0.05)
            {
                if (cur != target) { cur = target; return true; }
                return false;
            }
            cur += d * 0.14;
            return true;
        }

        double UsedFive() { return fiveUsed < 0 ? -1 : Math.Max(0, Math.Min(100, fiveUsed)); }
        double UsedWeek() { return weekUsed < 0 ? -1 : Math.Max(0, Math.Min(100, weekUsed)); }

        void OnAnim(object sender, EventArgs e)
        {
            bool sweeping = (DateTime.UtcNow - startTime).TotalMilliseconds < 1000;
            double tf = sweeping ? 100 : Math.Max(0, UsedFive());
            double tw = sweeping ? 100 : Math.Max(0, UsedWeek());
            bool ch = false;
            if (Approach(ref curFive, tf)) ch = true;
            if (Approach(ref curWeek, tw)) ch = true;
            bool hot = !subStale && (curFive >= 90 || curWeek >= 90);
            if ((ch || hot) && Visible) Invalidate();
        }

        // ---------- drawing ----------
        static Color Rgb(int r, int g, int b) { return Color.FromArgb(r, g, b); }

        static GraphicsPath RoundPath(RectangleF r, float rad)
        {
            float d = rad * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static Color Lerp(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        // usage 0..100 -> cyan (calm) -> amber (careful) -> red (almost at the limit)
        static Color ZoneColor(double v)
        {
            Color cyan = Rgb(56, 214, 255), amber = Rgb(255, 176, 32), red = Rgb(255, 72, 66);
            if (v <= 55) return cyan;
            if (v <= 78) return Lerp(cyan, amber, (v - 55) / 23.0);
            if (v <= 92) return Lerp(amber, red, (v - 78) / 14.0);
            return red;
        }

        void Txt(Graphics g, string s, Font f, Color c, float x, float y, StringAlignment al)
        {
            float w = 420f, h = 60f;
            float rx = al == StringAlignment.Center ? x - w / 2 : (al == StringAlignment.Near ? x : x - w);
            sf.Alignment = al;
            using (SolidBrush br = new SolidBrush(c))
                g.DrawString(s, f, br, new RectangleF(rx, y - h / 2, w, h), sf);
        }

        void WrapTxt(Graphics g, string s, Font f, Color c, RectangleF r)
        {
            using (SolidBrush br = new SolidBrush(c)) g.DrawString(s, f, br, r, sfWrap);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float s = ActualScale();
            g.ScaleTransform(s, s);
            float W = DesignWidth();

            RectangleF bg = new RectangleF(0, 0, W, DH);
            using (GraphicsPath gp = RoundPath(bg, 20f))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(bg, Rgb(17, 24, 32), Rgb(6, 9, 13), 90f))
                    g.FillPath(b, gp);
            }
            RectangleF inset = new RectangleF(1f, 1f, W - 2f, DH - 2f);
            using (GraphicsPath gp2 = RoundPath(inset, 19f))
            using (Pen p = new Pen(Rgb(44, 58, 72), 1.6f))
                g.DrawPath(p, gp2);

            float x = PAD;
            if (st.ShowFive)
            {
                DrawGauge(g, x + GW / 2, 120f, 108f, curFive, UsedFive(), "5시간 사용량", Countdown(fiveReset), subStale);
                x += GW;
            }
            DrawCenter(g, x);
            x += CW;
            if (st.ShowWeek)
            {
                DrawGauge(g, x + GW / 2, 120f, 108f, curWeek, UsedWeek(), "주간 사용량", Countdown(weekReset), subStale);
            }
        }

        string Countdown(DateTime resetUtc)
        {
            if (resetUtc == DateTime.MinValue) return subHave ? "사용 기록 없음" : "";
            TimeSpan ts = resetUtc - DateTime.UtcNow;
            if (ts.TotalSeconds <= 0) return "리셋됨 (갱신 대기)";
            if (ts.TotalHours >= 24) return "리셋 " + (int)ts.TotalDays + "일 " + ts.Hours + "시간 후";
            if (ts.TotalHours >= 1) return "리셋 " + (int)ts.TotalHours + "시간 " + ts.Minutes + "분 후";
            return "리셋 " + Math.Max(1, (int)Math.Ceiling(ts.TotalMinutes)) + "분 후";
        }

        void DrawGauge(Graphics g, float cx, float cy, float R, double cur, double actual, string title, string sub, bool stale)
        {
            double v = Math.Max(0, Math.Min(100, cur));
            bool known = actual >= 0;

            RectangleF outer = new RectangleF(cx - R, cy - R, 2 * R, 2 * R);
            using (LinearGradientBrush b = new LinearGradientBrush(outer, Rgb(56, 70, 84), Rgb(10, 14, 18), 65f))
                g.FillEllipse(b, outer);
            float R2 = R - 4f;
            RectangleF face = new RectangleF(cx - R2, cy - R2, 2 * R2, 2 * R2);
            using (LinearGradientBrush b = new LinearGradientBrush(face, Rgb(16, 23, 30), Rgb(6, 9, 12), 90f))
                g.FillEllipse(b, face);

            float ra = R - 18f;
            RectangleF arc = new RectangleF(cx - ra, cy - ra, 2 * ra, 2 * ra);
            using (Pen p = new Pen(Rgb(26, 37, 48), 9f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawArc(p, arc, 135f, 270f);
            }
            using (Pen p = new Pen(Rgb(92, 30, 32), 9f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawArc(p, arc, 135f + 243f, 27f);
            }

            Color zc = stale ? Rgb(112, 128, 142) : ZoneColor(v);
            float sweep = (float)(2.7 * v);
            if (sweep > 1f)
            {
                int ga = 55;
                if (known && !stale && v >= 90) ga = 55 + (int)(70 * (0.5 + 0.5 * Math.Sin(Environment.TickCount / 200.0)));
                using (Pen glow = new Pen(Color.FromArgb(ga, zc), 15f))
                {
                    glow.StartCap = LineCap.Round; glow.EndCap = LineCap.Round;
                    g.DrawArc(glow, arc, 135f, sweep);
                }
                using (Pen p = new Pen(zc, 7f))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawArc(p, arc, 135f, sweep);
                }
            }

            // ticks
            for (int i = 0; i <= 20; i++)
            {
                double pct = i * 5;
                bool major = (i % 5 == 0);
                double ang = (135 + 2.7 * pct) * Math.PI / 180.0;
                float r1 = ra - 10f, r2 = ra - (major ? 21f : 16f);
                bool lit = pct <= v;
                Color tc;
                if (pct >= 90) tc = lit ? Rgb(255, 110, 100) : Rgb(104, 48, 48);
                else tc = lit ? Rgb(222, 234, 242) : Rgb(66, 82, 95);
                using (Pen p = new Pen(tc, major ? 2.2f : 1.2f))
                    g.DrawLine(p, cx + (float)Math.Cos(ang) * r1, cy + (float)Math.Sin(ang) * r1,
                                  cx + (float)Math.Cos(ang) * r2, cy + (float)Math.Sin(ang) * r2);
            }
            // labels E - 1/2 - F
            string[] lab = { "E", "½", "F" };
            double[] lp = { 0, 50, 100 };
            for (int i = 0; i < 3; i++)
            {
                double ang = (135 + 2.7 * lp[i]) * Math.PI / 180.0;
                float lr = ra - 35f;
                Txt(g, lab[i], fTick, i == 2 ? Rgb(214, 100, 90) : Rgb(150, 168, 182),
                    cx + (float)Math.Cos(ang) * lr, cy + (float)Math.Sin(ang) * lr, StringAlignment.Center);
            }

            // needle
            double na = (135 + 2.7 * v) * Math.PI / 180.0;
            float ux = (float)Math.Cos(na), uy = (float)Math.Sin(na);
            float nx = -uy, ny = ux;
            float L = ra - 6f;
            PointF[] pts = new PointF[] {
                new PointF(cx + ux * L, cy + uy * L),
                new PointF(cx + nx * 3.8f, cy + ny * 3.8f),
                new PointF(cx - ux * 17f, cy - uy * 17f),
                new PointF(cx - nx * 3.8f, cy - ny * 3.8f)
            };
            Color nc = stale ? Rgb(150, 120, 100) : Rgb(255, 98, 52);
            using (Pen glow = new Pen(Color.FromArgb(70, nc), 6f))
            {
                glow.LineJoin = LineJoin.Round;
                g.DrawPolygon(glow, pts);
            }
            using (SolidBrush b = new SolidBrush(nc)) g.FillPolygon(b, pts);

            // hub
            RectangleF hub = new RectangleF(cx - 10, cy - 10, 20, 20);
            using (LinearGradientBrush b = new LinearGradientBrush(hub, Rgb(70, 84, 98), Rgb(14, 18, 24), 60f))
                g.FillEllipse(b, hub);
            using (Pen p = new Pen(Rgb(88, 104, 118), 1.2f)) g.DrawEllipse(p, hub);
            using (SolidBrush b = new SolidBrush(nc)) g.FillEllipse(b, cx - 3.5f, cy - 3.5f, 7f, 7f);

            // readout
            string num = known ? ((int)Math.Round(actual)).ToString() + "%" : "--";
            Color numC;
            if (!known || stale) numC = Rgb(128, 142, 154);
            else if (actual <= 55) numC = Rgb(236, 243, 248);
            else numC = ZoneColor(actual);
            Txt(g, num, fBig, numC, cx, cy + 0.42f * R, StringAlignment.Center);
            if (!string.IsNullOrEmpty(sub)) Txt(g, sub, fXs, Rgb(120, 138, 152), cx, cy + 0.65f * R, StringAlignment.Center);
            Txt(g, title, fMid, Rgb(176, 192, 204), cx, cy + 0.85f * R, StringAlignment.Center);
        }

        static string Abbrev(long n)
        {
            if (n >= 1000000) return (n / 1000000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M";
            if (n >= 1000) return (n / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            return n.ToString();
        }

        void DrawBar(Graphics g, float x, float y, float w, float h, double frac, bool known)
        {
            int segs = 14;
            float gap = 2f;
            float sw = (w - gap * (segs - 1)) / segs;
            int lit = (int)Math.Round(frac * segs);
            Color c;
            if (frac <= 0.15) c = Rgb(255, 72, 66);
            else if (frac <= 0.35) c = Rgb(255, 176, 32);
            else c = Rgb(70, 220, 140);
            for (int i = 0; i < segs; i++)
            {
                RectangleF r = new RectangleF(x + i * (sw + gap), y, sw, h);
                using (SolidBrush b = new SolidBrush(known && i < lit ? c : Rgb(27, 38, 49)))
                    g.FillRectangle(b, r);
            }
        }

        void DrawMeter(Graphics g, float x, float y, float w, string label, long rem, long lim)
        {
            bool known = lim > 0 && rem >= 0;
            Txt(g, label, fXs, Rgb(140, 158, 172), x, y, StringAlignment.Near);
            string val = known ? Abbrev(rem) + " / " + Abbrev(lim) : "--";
            Txt(g, val, fXs, Rgb(214, 226, 236), x + w, y, StringAlignment.Far);
            double frac = known ? Math.Min(1.0, (double)rem / lim) : 0;
            DrawBar(g, x, y + 10f, w, 8f, frac, known);
        }

        void DrawCenter(Graphics g, float x0)
        {
            float cx = x0 + CW / 2f;
            Txt(g, "CLAUDE", fBrand, Rgb(224, 122, 84), cx, 26f, StringAlignment.Center);
            if (!string.IsNullOrEmpty(plan))
                Txt(g, plan + " PLAN", fXs, Rgb(130, 148, 162), cx, 46f, StringAlignment.Center);
            using (Pen p = new Pen(Rgb(32, 44, 56), 1f)) g.DrawLine(p, x0 + 16f, 60f, x0 + CW - 16f, 60f);

            if (st.ShowApi)
            {
                Txt(g, "API RATE LIMIT", fXs, Rgb(120, 138, 152), cx, 74f, StringAlignment.Center);
                if (apiHave)
                {
                    DrawMeter(g, x0 + 14f, 92f, CW - 28f, "요청 잔여", reqRem, reqLim);
                    DrawMeter(g, x0 + 14f, 126f, CW - 28f, "토큰 잔여", tokRem, tokLim);
                }
                else
                {
                    string t;
                    if (!string.IsNullOrEmpty(apiMsg)) t = apiMsg;
                    else if (hasKey) t = "불러오는 중...";
                    else t = "API 키 없음\n우클릭 > API 키 설정";
                    WrapTxt(g, t, fXs, Rgb(128, 142, 154), new RectangleF(x0 + 12f, 90f, CW - 24f, 60f));
                }
            }
            else
            {
                Txt(g, DateTime.Now.ToString("HH:mm"), fClock, Rgb(214, 226, 236), cx, 100f, StringAlignment.Center);
                Txt(g, DateTime.Now.ToString("M월 d일 (ddd)", ko), fSm, Rgb(130, 148, 162), cx, 132f, StringAlignment.Center);
            }

            string msg = subMsg;
            if (string.IsNullOrEmpty(msg) && apiHave && !string.IsNullOrEmpty(apiMsg)) msg = apiMsg;
            if (!string.IsNullOrEmpty(msg))
                WrapTxt(g, msg, fXs, Rgb(255, 176, 32), new RectangleF(x0 + 10f, 156f, CW - 20f, 44f));

            string upd = subHave ? "갱신 " + subUpdated.ToString("HH:mm:ss") : "연결 대기 중";
            Txt(g, upd, fXs, Rgb(96, 112, 126), cx, 208f, StringAlignment.Center);
            string tags = "";
            if (st.Locked) tags += "[잠금] ";
            if (clickThrough) tags += "[클릭통과]";
            if (tags.Length > 0) Txt(g, tags, fXs, Rgb(120, 138, 152), cx, 224f, StringAlignment.Center);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (animTimer != null) animTimer.Dispose();
                if (secTimer != null) secTimer.Dispose();
                if (fBig != null) fBig.Dispose();
                if (fMid != null) fMid.Dispose();
                if (fSm != null) fSm.Dispose();
                if (fXs != null) fXs.Dispose();
                if (fTick != null) fTick.Dispose();
                if (fBrand != null) fBrand.Dispose();
                if (fClock != null) fClock.Dispose();
                if (sf != null) sf.Dispose();
                if (sfWrap != null) sfWrap.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    static class Program
    {
        public static bool JustUpdated;

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--statusline") { StatusBridge.Run(); return; }
            try { Native.SetProcessDPIAware(); } catch { }
            foreach (string a in args) if (a == "--updated") JustUpdated = true;
            bool created;
            Mutex mutex = new Mutex(true, "Local\\ClaudeGaugeOverlay", out created);
            if (!created && JustUpdated)
            {
                for (int i = 0; i < 20 && !created; i++)
                {
                    mutex.Close();
                    Thread.Sleep(500);
                    mutex = new Mutex(true, "Local\\ClaudeGaugeOverlay", out created);
                }
            }
            if (!created)
            {
                MessageBox.Show("이미 실행 중이에요.\n화면 오른쪽 아래 트레이(^) 아이콘을 확인해 보세요.", "Claude 잔여량");
                return;
            }
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new GaugeForm());
            GC.KeepAlive(mutex);
        }
    }
}
