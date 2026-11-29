// 右上角"当前用户"的 Steam 登录：用 Steam 官方 OpenID 登录页，登录后浏览器跳回本机 127.0.0.1 的临时端口，
// 看门猫只拿到 SteamID（不经手密码），再读公开的昵称和头像。
// 有 Steam Web API Key 时用官方接口，没有就读公开资料页（?xml=1）。Key、SteamID、头像都只存在本机
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace WatchDog
{
    partial class Monitor
    {
        const string SteamOpenId = "https://steamcommunity.com/openid/login";
        string steamId, steamName;     // 登录后才有；退出登录就清空，回到自己设的名字和头像
        DateTime steamAt;              // 上次读到资料的时间（每 12 小时在后台刷新一次）
        Bitmap steamAvatar;
        bool steamBusy; volatile bool steamCancel;
        ContextMenuStrip steamMenu;

        string SteamAvatarPath { get { return Path.Combine(RulesDir, "steam-avatar.png"); } }
        bool SteamOn { get { return !demoMode && !string.IsNullOrEmpty(steamId); } }
        string ShownName { get { return SteamOn && !string.IsNullOrEmpty(steamName) ? steamName : userName; } }
        Bitmap ShownAvatar { get { return SteamOn && steamAvatar != null ? steamAvatar : avatar; } }

        // 右上角徽章的位置（没登录时是"Steam 登录"按钮）
        Rectangle SteamBadgeRect(int w) { return SteamOn || steamBusy ? new Rectangle(w - 98, AvY, 84, 18) : new Rectangle(w - 108, AvY, 94, 18); }

        void LoadSteam(Dictionary<string, object> d)
        {
            if (d == null) return;
            string id = Json.Str(d, "steamId");
            if (string.IsNullOrEmpty(id) || !Regex.IsMatch(id, @"^\d{17}$")) return;
            steamId = id; steamName = Json.Str(d, "steamName");
            DateTime t; if (DateTime.TryParse(Json.Str(d, "steamAt") ?? "", out t)) steamAt = t;
            try { if (File.Exists(SteamAvatarPath)) { using (Image img = Image.FromFile(SteamAvatarPath)) SetSteamAvatar(MakeAvatar(img)); } } catch { }
            if (!selfTest && (DateTime.Now - steamAt).TotalHours >= 12) SteamRefresh(false);
        }

        void SaveProfile()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["name"] = userName;
            if (!string.IsNullOrEmpty(steamId)) { d["steamId"] = steamId; d["steamName"] = steamName ?? ""; d["steamAt"] = steamAt.ToString("s"); }
            try { Json.WriteFile(ProfilePath, d); } catch (Exception ex) { Say("没能保存：" + ex.Message); }
        }

        void SetSteamAvatar(Bitmap b) { Bitmap old = steamAvatar; steamAvatar = b; if (old != null) old.Dispose(); }

        // 点了右上角：没登录 → 左键直接去登录、右键出菜单；已登录 → 菜单；等待中再点 = 取消
        void SteamClick(MouseEventArgs e)
        {
            if (steamBusy) { steamCancel = true; return; }
            if (!SteamOn && e.Button == MouseButtons.Left) { SteamLogin(); return; }
            ShowSteamMenu(e.Location);
        }

        void ShowSteamMenu(Point at)
        {
            if (steamMenu == null)
            {
                steamMenu = new ContextMenuStrip(); steamMenu.Renderer = menu.Renderer; steamMenu.Font = fCN;
                ToolStripMenuItem login = MenuItem(steamMenu, "用 Steam 登录", delegate { SteamLogin(); });
                ToolStripMenuItem refresh = MenuItem(steamMenu, "刷新昵称和头像", delegate { SteamRefresh(true); });
                ToolStripMenuItem page = MenuItem(steamMenu, "打开我的 Steam 主页", delegate { OpenUrl("https://steamcommunity.com/profiles/" + steamId); });
                MenuItem(steamMenu, "设置 Steam Web API Key……", delegate { AskSteamKey(); });
                ToolStripMenuItem logout = MenuItem(steamMenu, "退出 Steam 登录", delegate { SteamLogout(); });
                steamMenu.Opening += delegate { bool on = SteamOn; login.Visible = !on; refresh.Visible = on; page.Visible = on; logout.Visible = on; };
            }
            steamMenu.Show(profile, at);
        }

        static void OpenUrl(string url) { try { Process.Start(url); } catch { } }

        void AskSteamKey()
        {
            string old = Json.Str(ReadSettings(), "steamApiKey") ?? "";
            string k = Prompt("Steam Web API Key", "在 steamcommunity.com/dev/apikey 申请（域名填 localhost 就行）。\n可以留空：留空时从公开资料页读昵称和头像。\nKey 只存在本机 data\\settings.json。", old);
            if (k == null) return;
            k = k.Trim();
            if (k.Length > 0 && !Regex.IsMatch(k, "^[0-9A-Fa-f]{32}$")) { Say("这不像 Steam 的 Key（应该是 32 位的 0-9 / A-F）。"); return; }
            WriteSetting("steamApiKey", k);
            if (SteamOn) SteamRefresh(true);
        }

        void SteamLogout()
        {
            steamId = null; steamName = null; steamAt = DateTime.MinValue; SetSteamAvatar(null);
            try { if (File.Exists(SteamAvatarPath)) File.Delete(SteamAvatarPath); } catch { }
            SaveProfile(); profile.Invalidate();
        }

        static string Esc(string s) { return Uri.EscapeDataString(s); }

        void SteamLogin()
        {
            if (steamBusy) return;
            TcpListener l;
            try { l = new TcpListener(IPAddress.Loopback, 0); l.Start(); }
            catch (Exception ex) { Say("没能打开本机登录回调端口：" + ex.Message); return; }
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            string realm = "http://127.0.0.1:" + port + "/", back = realm + "steam";
            const string ns = "http://specs.openid.net/auth/2.0", sel = "http://specs.openid.net/auth/2.0/identifier_select";
            string url = SteamOpenId + "?openid.ns=" + Esc(ns) + "&openid.mode=checkid_setup&openid.return_to=" + Esc(back)
                + "&openid.realm=" + Esc(realm) + "&openid.identity=" + Esc(sel) + "&openid.claimed_id=" + Esc(sel);
            steamBusy = true; steamCancel = false; profile.Invalidate();
            try { Process.Start(url); }
            catch (Exception ex) { l.Stop(); steamBusy = false; profile.Invalidate(); Say("没能打开浏览器：" + ex.Message); return; }

            Thread t = new Thread(delegate ()
            {
                string id = null, err = null;
                try { id = WaitSteamCallback(l, back, out err); }
                catch (Exception ex) { err = ex.Message; }
                finally { try { l.Stop(); } catch { } }
                string name = null; Bitmap av = null;
                if (id != null) { try { FetchSteamProfile(id, out name, out av); } catch (Exception ex) { err = "已登录，但没读到资料：" + ex.Message; } }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        steamBusy = false;
                        if (id != null)
                        {
                            steamId = id;
                            if (!string.IsNullOrEmpty(name)) steamName = name;
                            if (av != null) { SetSteamAvatar(av); try { av.Save(SteamAvatarPath, System.Drawing.Imaging.ImageFormat.Png); } catch { } }
                            if (name != null) steamAt = DateTime.Now;
                            SaveProfile();
                        }
                        profile.Invalidate();
                        if (err != null && !steamCancel) Say("Steam 登录没完成：" + err);
                    });
                }
                catch { if (av != null) av.Dispose(); }
            });
            t.IsBackground = true; t.Start();
        }

        // 等浏览器跳回来（最多 5 分钟），校验这次登录确实来自 Steam，返回 SteamID64
        string WaitSteamCallback(TcpListener l, string back, out string err)
        {
            err = null;
            DateTime end = DateTime.Now.AddMinutes(5);
            while (true)
            {
                if (steamCancel) { err = "已取消"; return null; }
                if (DateTime.Now > end) { err = "等了 5 分钟没等到浏览器返回"; return null; }
                if (!l.Pending()) { Thread.Sleep(150); continue; }
                using (TcpClient c = l.AcceptTcpClient())
                {
                    c.ReceiveTimeout = 5000; c.SendTimeout = 5000;
                    NetworkStream s = c.GetStream();
                    string line = new StreamReader(s, Encoding.ASCII).ReadLine() ?? "";
                    // GET /steam?openid.mode=id_res&... HTTP/1.1
                    Match m = Regex.Match(line, @"^GET (/steam\?\S*) HTTP");
                    if (!m.Success) { Reply(s, 404, "Not found"); continue; }
                    Dictionary<string, string> q = ParseQuery(m.Groups[1].Value.Substring(7));
                    string mode = Get(q, "openid.mode");
                    if (mode == "cancel") { Reply(s, 200, Page("已取消登录", "可以关掉这个页面了。")); err = "在 Steam 页面上取消了"; return null; }
                    string claimed = Get(q, "openid.claimed_id") ?? "";
                    Match idm = Regex.Match(claimed, @"^https://steamcommunity\.com/openid/id/(\d{17})$");
                    if (mode != "id_res" || Get(q, "openid.return_to") != back || Get(q, "openid.op_endpoint") != SteamOpenId || !idm.Success)
                    { Reply(s, 400, Page("登录信息不对", "请回到 WatchCat 重新点 Steam 登录。")); err = "浏览器返回的登录信息不对"; return null; }
                    if (!SteamVerify(q)) { Reply(s, 400, Page("Steam 没确认这次登录", "请回到 WatchCat 重新登录。")); err = "Steam 没确认这次登录"; return null; }
                    Reply(s, 200, Page("登录成功", "WatchCat 已拿到你的 Steam 昵称和头像，可以关掉这个页面了。"));
                    return idm.Groups[1].Value;
                }
            }
        }

        static string Get(Dictionary<string, string> d, string k) { string v; return d.TryGetValue(k, out v) ? v : null; }
        static Dictionary<string, string> ParseQuery(string qs)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            foreach (string part in qs.Split('&'))
            {
                int i = part.IndexOf('='); if (i <= 0) continue;
                d[Uri.UnescapeDataString(part.Substring(0, i).Replace('+', ' '))] = Uri.UnescapeDataString(part.Substring(i + 1).Replace('+', ' '));
            }
            return d;
        }
        static string Page(string title, string msg)
        {
            return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>WatchCat · " + title + "</title></head>"
                + "<body style=\"background:#0b1220;color:#cfe8ff;font-family:'Microsoft YaHei',sans-serif;display:flex;align-items:center;justify-content:center;height:90vh\">"
                + "<div style=\"text-align:center\"><h2 style=\"color:#3fd0ff\">" + title + "</h2><p>" + msg + "</p></div></body></html>";
        }
        static void Reply(Stream s, int code, string html)
        {
            byte[] body = Encoding.UTF8.GetBytes(html);
            string head = "HTTP/1.1 " + code + (code == 200 ? " OK" : code == 404 ? " Not Found" : " Bad Request")
                + "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            try { s.Write(h, 0, h.Length); s.Write(body, 0, body.Length); s.Flush(); } catch { }
        }

        // 把浏览器带回来的签名原样交回 Steam 核对（check_authentication），防止有人伪造回调
        static bool SteamVerify(Dictionary<string, string> q)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in q)
            {
                if (!kv.Key.StartsWith("openid.")) continue;
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Esc(kv.Key)).Append('=').Append(Esc(kv.Key == "openid.mode" ? "check_authentication" : kv.Value));
            }
            byte[] body = Encoding.ASCII.GetBytes(sb.ToString());
            HttpWebRequest req = Web(SteamOpenId);
            req.Method = "POST"; req.ContentType = "application/x-www-form-urlencoded"; req.ContentLength = body.Length;
            using (Stream rs = req.GetRequestStream()) rs.Write(body, 0, body.Length);
            using (WebResponse resp = req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return Regex.IsMatch(sr.ReadToEnd(), @"(^|\n)is_valid:true");
        }

        static HttpWebRequest Web(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 15000; req.ReadWriteTimeout = 15000; req.UserAgent = "WatchCat";
            return req;
        }
        static string GetText(string url)
        {
            using (WebResponse resp = Web(url).GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
        }

        // 昵称 + 头像：有 Key 用官方接口，没有或失败就读公开资料页
        void FetchSteamProfile(string id, out string name, out Bitmap av)
        {
            name = null; string img = null;
            string key = Json.Str(ReadSettings(), "steamApiKey");
            if (!string.IsNullOrEmpty(key))
            {
                try
                {
                    Dictionary<string, object> d = Json.Parse(GetText("https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v2/?key=" + Esc(key) + "&steamids=" + id)) as Dictionary<string, object>;
                    List<Dictionary<string, object>> players = Json.Objects(d != null && Json.Obj(d, "response") != null ? Json.Obj(d, "response")["players"] : null);
                    if (players.Count > 0) { name = Json.Str(players[0], "personaname"); img = Json.Str(players[0], "avatarfull"); }
                }
                catch { }
            }
            if (string.IsNullOrEmpty(name))
            {
                string xml = GetText("https://steamcommunity.com/profiles/" + id + "/?xml=1");
                Match n = Regex.Match(xml, @"<steamID><!\[CDATA\[(.*?)\]\]></steamID>", RegexOptions.Singleline);
                Match a = Regex.Match(xml, @"<avatarFull><!\[CDATA\[(.*?)\]\]></avatarFull>", RegexOptions.Singleline);
                if (!n.Success) throw new Exception("资料页里没有昵称");
                name = WebUtilityDecode(n.Groups[1].Value);
                if (a.Success) img = a.Groups[1].Value.Trim();
            }
            name = name.Trim(); if (name.Length > 32) name = name.Substring(0, 32);
            av = null;
            if (!string.IsNullOrEmpty(img) && img.StartsWith("https://"))
            {
                using (WebResponse resp = Web(img).GetResponse())
                using (Stream rs = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    rs.CopyTo(ms); ms.Position = 0;
                    using (Image src = Image.FromStream(ms)) av = MakeAvatar(src);
                }
            }
        }
        static string WebUtilityDecode(string s) { return WebUtility.HtmlDecode(s); }

        // 后台刷新昵称和头像（loud = 用户点的，失败要说）
        void SteamRefresh(bool loud)
        {
            if (steamBusy || string.IsNullOrEmpty(steamId)) return;
            steamBusy = true; steamCancel = false; if (profile != null) profile.Invalidate();
            string id = steamId;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string name = null, err = null; Bitmap av = null;
                try { FetchSteamProfile(id, out name, out av); } catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        steamBusy = false;
                        if (err == null && steamId == id)
                        {
                            steamName = name; steamAt = DateTime.Now;
                            if (av != null) { SetSteamAvatar(av); av = null; try { steamAvatar.Save(SteamAvatarPath, System.Drawing.Imaging.ImageFormat.Png); } catch { } }
                            SaveProfile();
                        }
                        if (av != null) av.Dispose();
                        if (profile != null) profile.Invalidate();
                        if (err != null && loud) Say("没读到 Steam 资料：" + err);
                    });
                }
                catch { if (av != null) av.Dispose(); }
            });
        }

        // 右上角徽章
        void PaintSteamBadge(Graphics g, int w)
        {
            Rectangle r = SteamBadgeRect(w);
            if (SteamOn && !steamBusy) { Badge(g, "STEAM", 0, r.X, r.Y, r.Width, r.Height); return; }
            PointF[] p = { new PointF(r.X + 8, r.Y), new PointF(r.Right, r.Y), new PointF(r.Right - 8, r.Bottom), new PointF(r.X, r.Bottom) };
            g.DrawPolygon(pCyanThin, p);
            Txt(g, !steamBusy ? "Steam 登录" : SteamOn ? "读取中…" : "等待登录…", fCN, cCyan, r.X, r.Y - 1, r.Width, r.Height + 2, tfC);
        }
    }
}
