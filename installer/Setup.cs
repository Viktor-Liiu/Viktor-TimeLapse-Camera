using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using System.Security.Cryptography;
using Microsoft.Win32;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("Viktor's TimeLapse Camera")]
[assembly: AssemblyProduct("Viktor's TimeLapse Camera")]
[assembly: AssemblyCompany("Viktor (Xuanyu) Liu")]
[assembly: AssemblyVersion(BuildVersion.Assembly)]
[assembly: AssemblyInformationalVersion(BuildVersion.Display)]

internal sealed class Setup : Form
{
    const string Title = "Viktor's TimeLapse Camera";
    const string AppId = "ViktorTimeLapse";
    const string ARP = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId;
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppId);
    static readonly string Target = Path.Combine(Home, AppId + ".exe");
    static readonly string RemoveExe = Path.Combine(Home, "Uninstall.exe");
    static readonly string Link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Title + ".lnk");
    static readonly Assembly Self = Assembly.GetExecutingAssembly();
    static readonly string[] Words = {
        "Install|安装|安裝|Установить|インストール",
        "Uninstall|卸载|解除安裝|Удалить|アンインストール",
        "Cancel|取消|取消|Отмена|キャンセル",
        "Done|完成|完成|Готово|完了",
        "Open camera app|打开应用|開啟應用程式|Открыть|アプリを開く",
        "Install for your Windows account. You can open the app from the Start menu.|仅为当前 Windows 用户安装。可从开始菜单打开应用。|只為目前的 Windows 使用者安裝。可從開始功能表開啟應用程式。|Установить для текущего пользователя Windows. Приложение появится в меню «Пуск».|現在のユーザー用にインストールします。スタートメニューからアプリを開けます。",
        "Remove the app and its sign-in entry? Your photos, videos and settings will be kept.|卸载应用并移除登录启动项？照片、视频和设置会保留。|解除安裝應用程式並移除登入啟動項目？相片、影片和設定會保留。|Удалить приложение и запись автозапуска? Снимки, видео и настройки сохранятся.|アプリと自動起動の設定を削除しますか？写真、動画、設定は残ります。",
        "Installing and verifying files…|正在安装并校验文件…|正在安裝並驗證檔案…|Установка и проверка файлов…|ファイルをインストールして確認しています…",
        "Uninstalling…|正在卸载…|正在解除安裝…|Удаление…|アンインストール中…",
        "Installed. Open the app to choose your cameras and photo folder.|安装完成。打开应用后可选择摄像头和照片目录。|安裝完成。開啟應用程式後可選擇攝影機和相片資料夾。|Готово. Откройте приложение и выберите камеры и папку для снимков.|インストールが完了しました。アプリでカメラと写真の保存先を選択してください。",
        "Uninstalled. Photos, videos and settings were kept.|已卸载。照片、视频和设置已保留。|已解除安裝。已保留相片、影片和設定。|Приложение удалено. Снимки, видео и настройки сохранены.|アンインストールしました。写真、動画、設定は保持されました。",
        "Exit the app from the system tray and try again.|请从系统托盘退出应用后重试。|請從系統匣結束應用程式後再試。|Закройте приложение через системный трей и повторите попытку.|タスクトレイからアプリを終了して再試行してください。",
        "This installation or one of its files has changed. No files were overwritten.|检测到安装信息或文件有变动，未覆盖文件。|偵測到安裝資訊或檔案有變動，未覆蓋檔案。|Установка или файлы изменились. Перезаписи не было.|インストール情報またはファイルが変更されています。上書きしていません。",
        "Installation folder|安装目录|安裝資料夾|Папка установки|インストール先",
        "Update|更新|更新|Обновить|更新",
        "Update to " + BuildVersion.Display + ". Your settings, photos and videos will be kept.|更新至 " + BuildVersion.Display + "。设置、照片和视频会保留。|更新至 " + BuildVersion.Display + "。設定、相片和影片會保留。|Обновить до версии " + BuildVersion.Display + ". Настройки, снимки и видео сохранятся.|" + BuildVersion.Display + " に更新します。設定、写真、動画は保持されます。",
        "Verifying and updating the app…|正在校验并更新应用…|正在驗證並更新應用程式…|Проверка и обновление приложения…|アプリを検証して更新しています…",
        "Updated to " + BuildVersion.Display + ". Your photos, videos and settings are unchanged.|已更新至 " + BuildVersion.Display + "。照片、视频和设置已保留。|已更新至 " + BuildVersion.Display + "。相片、影片和設定已保留。|Установлена версия " + BuildVersion.Display + ". Снимки, видео и настройки сохранены.|" + BuildVersion.Display + " に更新しました。写真、動画、設定は保持されました。",
        "Another installation is running. Try again later.|另一安装程序正在运行，请稍后重试。|另一個安裝程式正在執行，請稍後再試。|Установка уже запущена. Повторите попытку позже.|別のインストールが進行中です。しばらくしてから再試行してください。",
        "The previous version could not be fully restored. Backup folder|未能完整还原旧版本。备份目录|無法完整還原舊版本。備份資料夾|Не удалось полностью восстановить старую версию. Резервные копии|以前のバージョンを完全に復元できませんでした。バックアップ先",
        "Waiting for the camera app to close…|正在等待相机应用退出…|正在等待相機應用程式結束…|Ожидание закрытия приложения…|カメラアプリの終了を待っています…"
    };
#if REMOVE
    static readonly bool Removing = true;
#else
    static readonly bool Removing = false;
#endif
    int lang;
    bool running, done;
    readonly bool upgrading = !Removing && File.Exists(Target);
    int updaterPid = 0;
    int exitCode;
    readonly ComboBox languages = new ComboBox();
    readonly Label description = new Label();
    readonly Label location = new Label();
    readonly Button primary = new Button();
    readonly Button cancel = new Button();
    readonly ProgressBar progress = new ProgressBar();
    string T(int i) { return Words[i].Split('|')[lang]; }

    [STAThread]
    static int Main(string[] args)
    {
#if !REMOVE
        // Test only. Extract to a new folder. No installation or registry operations.
        if (args.Length == 2 && args[0] == "/verify")
        {
            try
            {
                var path = Path.GetFullPath(args[1]);
                if (Directory.Exists(path) || File.Exists(path)) return 2;
                Extract(path, delegate(int value) {});
                return 0;
            }
            catch { return 3; }
        }
#else
        // A temporary copy lets Windows release the installed executable before
        // the user confirms removal. The uninstaller never accepts a target path.
        if (string.Equals(Self.Location, RemoveExe, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string copy = Path.Combine(Path.GetTempPath(), AppId + "-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(RemoveExe, copy, false);
                Process.Start(new ProcessStartInfo(copy) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
                return 0;
            }
            catch (Exception e) { MessageBox.Show(e.Message, Title); return 1; }
        }
#endif
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var f = new Setup())
        {
#if !REMOVE
            if (args.Length != 0)
            {
                int pid;
                if (args.Length != 3 || args[0] != "--update" || args[1] != "--wait-pid" ||
                    !int.TryParse(args[2], System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out pid) || pid <= 0 ||
                    pid == Process.GetCurrentProcess().Id || !f.upgrading) return 4;
                f.updaterPid = pid;
                f.Shown += f.Run;
            }
#endif
            Application.Run(f);
            return f.exitCode;
        }
    }

    Setup()
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96,96);
        ClientSize = new Size(620, 326);
        BackColor = Color.White;
        Icon = Icon.ExtractAssociatedIcon(Self.Location);
        Font = new Font("Segoe UI", 10);
        ForeColor = Color.FromArgb(16, 44, 80);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        var logo = new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(26, 27), Size = new Size(49,49) };
        var heading = new Label { Text = Title, Font = new Font("Segoe UI Semibold", 15), AutoSize = true, ForeColor = Color.FromArgb(9,38,84), Location = new Point(84, 22) };
        languages.SetBounds(439, 29, 151, 32);
        languages.DropDownStyle = ComboBoxStyle.DropDownList;
        languages.Items.AddRange(new object[]{"English", "简体中文", "繁體中文", "Русский", "日本語"});
        var author = new Label { Text = "Viktor (Xuanyu) Liu    ·    " + BuildVersion.Display + "    ·    Windows x64", ForeColor = Color.FromArgb(72,99,130), Location = new Point(86, 59), AutoSize = true };
        description.SetBounds(29, 103, 560, 53);
        location.SetBounds(29, 160, 560, 27);
        location.ForeColor = Color.SlateGray;
        var path = new TextBox { ReadOnly = true, Text = Home, BorderStyle = BorderStyle.None, BackColor = Color.White };
        path.SetBounds(30, 186, 561, 29);
        progress.SetBounds(30, 225, 560, 6);
        progress.Visible = false;
        primary.SetBounds(400, 260, 190, 41);
        cancel.SetBounds(235, 260, 150, 41);
        primary.BackColor = Color.FromArgb(12, 96, 158);
        primary.ForeColor = Color.White;
        primary.FlatStyle = cancel.FlatStyle = FlatStyle.Flat;
        primary.FlatAppearance.BorderSize = 0;
        cancel.FlatAppearance.BorderColor = Color.LightGray;
        Controls.AddRange(new Control[]{logo,heading,author,languages,description,location,path,progress,cancel,primary});
        languages.SelectedIndexChanged += delegate { lang = languages.SelectedIndex; RefreshUi(); };
        languages.SelectedIndex = 0;
        primary.Click += Run;
        cancel.Click += delegate { Close(); };
        CancelButton = cancel;
        FormClosing += delegate(object sender, FormClosingEventArgs e) { e.Cancel = running && e.CloseReason == CloseReason.UserClosing; };
    }

    void RefreshUi()
    {
        Text = Title + "   ·   " + T(Removing ? 1 : upgrading ? 14 : 0);
        description.Text = upgrading ? T(done ? 17 : running ? 16 : 15) : T((done ? 9 : running ? 7 : 5) + (Removing ? 1 : 0));
        location.Text = T(13);
        primary.Text = T(done ? (Removing ? 3 : 4) : (Removing ? 1 : upgrading ? 14 : 0));
        cancel.Text = T(done ? 3 : 2);
        cancel.Visible = !(done && Removing);
        cancel.Enabled = primary.Enabled = languages.Enabled = !running;
        progress.Visible = running;
    }

    async void Run(object sender, EventArgs args)
    {
        if (running) return;
        if (done)
        {
            if (!Removing)
            {
                try { Process.Start(new ProcessStartInfo(Target) { UseShellExecute = false, WorkingDirectory = Home }); }
                catch (Exception e) { MessageBox.Show(this, e.Message, Title); }
            }
            Close();
            return;
        }
        running = true;
        progress.Value = 0;
        RefreshUi();
        try
        {
            using (var exclusive = new System.Threading.Mutex(false, @"Local\ViktorTimeLapse.Setup." + System.Security.Principal.WindowsIdentity.GetCurrent().User.Value))
            {
                try { if (!exclusive.WaitOne(0)) throw new InvalidOperationException(T(18)); }
                catch (System.Threading.AbandonedMutexException) { }
                try
                {
#if !REMOVE
            if (updaterPid != 0)
            {
                description.Text = T(20);
                await Task.Run(delegate { WaitForApp(updaterPid); });
                description.Text = T(16);
            }
#endif
            EnsureClosed();
            Action<int> update = delegate(int n) { BeginInvoke(new Action(delegate { progress.Value = n; })); };
#if REMOVE
            await Task.Run(delegate { Remove(update); });
#else
            if (upgrading != File.Exists(Target)) throw new InvalidOperationException(T(12));
            await Task.Run(delegate { Install(update); });
#endif
            done = true;
                }
                finally { exclusive.ReleaseMutex(); }
            }
        }
        catch (Exception e) { exitCode = 1; MessageBox.Show(this, e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { running = false; RefreshUi(); }
        if (done) exitCode = 0;
        if (updaterPid != 0)
        {
            if (done)
            {
                try { Process.Start(new ProcessStartInfo(Target) { UseShellExecute = false, WorkingDirectory = Home }); }
                catch (Exception e) { exitCode = 5; MessageBox.Show(this, e.Message, Title); }
            }
            Close();
        }
    }

    void EnsureClosed()
    {
        using (var current = Process.GetCurrentProcess())
        foreach (var p in Process.GetProcessesByName(AppId))
        using (p)
        {
            try { if (!p.HasExited && p.SessionId == current.SessionId) throw new IOException(T(11)); }
            catch (InvalidOperationException) { }
        }
    }

    void WaitForApp(int pid)
    {
        Process p;
        try { p = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (p)
        {
            try
            {
                if (p.HasExited) return;
                if (!string.Equals(p.MainModule.FileName, Target, StringComparison.OrdinalIgnoreCase) ||
                    !p.WaitForExit(60000)) throw new IOException(T(11));
            }
            catch (Exception) { if (!p.HasExited) throw; }
        }
    }

    static Dictionary<string,string> Catalog() { return Catalog(Self); }
    static Dictionary<string,string> Catalog(Assembly source)
    {
        var items = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using (var input = new StreamReader(source.GetManifestResourceStream("catalog"), Encoding.UTF8))
        {
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Length < 66 || line[64] != ' ' || !line.Substring(0,64).All(Uri.IsHexDigit)) throw new InvalidDataException();
                var name = line.Substring(65);
                if (name.Split('/').Any(p => p == "." || p == ".." || string.IsNullOrWhiteSpace(p) ||
                    p.EndsWith(".") || p.EndsWith(" ") || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) throw new InvalidDataException();
                items.Add(name, line.Substring(0,64));
            }
        }
        return items;
    }

    // Only catalogued build entries are eligible for extraction or removal.
    // Never traverse a junction or follow a symlink within the program folder.
    static string Under(string root, string name)
    {
        string path = Path.GetFullPath(Path.Combine(root, name.Replace('/', '\\')));
        if (name.Contains(":") || !path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(name);
        for (string p = path; p != null; p = Path.GetDirectoryName(p))
        {
            if ((Directory.Exists(p) || File.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(p);
            if (string.Equals(p, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return path;
    }

    static bool Matches(string path, string expected)
    {
        using (var input = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "") == expected;
    }

    static void TrimDirectories(string root, IEnumerable<string> files)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
            for (string d = Path.GetDirectoryName(file); d != null && d.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase); d = Path.GetDirectoryName(d)) dirs.Add(d);
        foreach (string d in dirs.OrderByDescending(p => p.Length).Concat(new string[]{root}))
        {
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d, false); }
            catch (IOException) {}
        }
    }

#if !REMOVE
    static List<string> Extract(string root, Action<int> update)
    {
        var expected = Catalog();
        var written = new List<string>();
        Directory.CreateDirectory(root);
        try
        {
            using (var stream = Self.GetManifestResourceStream("payload"))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                long total = archive.Entries.Sum(e => e.Length);
                long current = 0;
                foreach (var item in archive.Entries)
                {
                    string hash;
                    if (!expected.TryGetValue(item.FullName, out hash)) throw new InvalidDataException(item.FullName);
                    string file = Under(root, item.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var input = item.Open())
                    {
                        written.Add(file);
                        input.CopyTo(output);
                    }
                    if (!Matches(file, hash)) throw new InvalidDataException(item.FullName);
                    expected.Remove(item.FullName);
                    current += item.Length;
                    update((int)(current * 95 / Math.Max(1,total)));
                }
            }
            if (expected.Count != 0) throw new InvalidDataException("Incomplete package.");
            return written;
        }
        catch
        {
            foreach (var file in written) File.Delete(file);
            TrimDirectories(root, written);
            throw;
        }
    }

    static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    // Inspect the previous uninstaller as metadata only. All versions since 1.0.0
    // embed the hashes of the files that the old installation actually owns.
    Assembly previousAssembly;
    string previousHash;
    Dictionary<string,string> Prior(string home)
    {
        var uninstaller = Under(home, "Uninstall.exe");
        var info = new FileInfo(uninstaller);
        if (!info.Exists || info.Length > 16 * 1024 * 1024) throw new InvalidDataException(T(12));
        var bytes = File.ReadAllBytes(uninstaller);
        string currentHash;
        using (var h = SHA256.Create()) currentHash = BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "");
        // .NET Framework only permits one reflection-only load of an assembly
        // identity. A retry can reuse that metadata only for identical bytes.
        if (previousAssembly == null)
        {
            previousAssembly = Assembly.ReflectionOnlyLoad(bytes);
            previousHash = currentHash;
        }
        if (!Same(previousHash, currentHash)) throw new InvalidDataException(T(12));
        var old = previousAssembly;
        var resource = old.GetManifestResourceInfo("catalog");
        var product = old.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == typeof(AssemblyProductAttribute).FullName);
        if (!Same(old.GetName().Name, "Uninstall") || old.GetName().Version > Self.GetName().Version ||
            product == null || (string)product.ConstructorArguments[0].Value != Title ||
            resource == null || resource.FileName != null || (resource.ResourceLocation & ResourceLocation.Embedded) == 0)
            throw new InvalidDataException(T(12));
        var owned = Catalog(old);
        if (!owned.ContainsKey(AppId + ".exe") || !owned.ContainsKey("ffmpeg.exe")) throw new InvalidDataException(T(12));
        owned.Add("Uninstall.exe", currentHash);
        return owned;
    }

    void Install(Action<int> update)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(ARP))
        {
            if (upgrading != (key != null) || (key != null &&
                (!Same(key.GetValue("InstallLocation") as string, Home) ||
                 !Same(key.GetValue("UninstallString") as string, "\"" + RemoveExe + "\""))))
                throw new IOException(T(12));
        }
        ApplyPayload(Home, upgrading, update, Register, EnsureClosed);
    }

    static void CleanWork(string root, IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception e) { Debug.WriteLine(e); }
        }
        try { TrimDirectories(root, files); } catch (Exception e) { Debug.WriteLine(e); }
    }

    // New files are extracted and SHA-256 verified before any installed file
    // changes. Stage and backup are siblings so all renames stay on one volume.
    void ApplyPayload(string home, bool upgrade, Action<int> update, Action<long> register, Action guard)
    {
        var parent = Directory.GetParent(home).FullName;
        var prefix = Path.Combine(parent, "." + AppId + "-" + Guid.NewGuid().ToString("N"));
        string stage = prefix + "-new", backup = prefix + "-old";
        if (Directory.Exists(stage) || Directory.Exists(backup)) throw new IOException(T(12));
        var files = Catalog();
        var prior = upgrade ? Prior(home) : new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var incoming = Extract(stage, delegate(int n) { update(n * 70 / 95); });
        var keepBackup = false;
        var backedUp = new List<string>();
        var installed = new List<string>();
        var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var createdDirs = new List<string>();
        try
        {
            long size = incoming.Sum(p => new FileInfo(p).Length);
            var retire = new List<string>();
            int count = 0;
            foreach (var name in files.Keys.Union(prior.Keys, StringComparer.OrdinalIgnoreCase))
            {
                var path = Under(home, name);
                bool replace = files.ContainsKey(name);
                if (Directory.Exists(path) && replace) throw new IOException(T(12) + "\n" + path);
                if (!File.Exists(path)) continue;
                string hash;
                if (!prior.TryGetValue(name, out hash) || !Matches(path, hash))
                {
                    // Preserve modified obsolete files. An unmanaged file at a
                    // required destination must never be overwritten.
                    if (!replace) continue;
                    throw new IOException(T(12) + "\n" + path);
                }
                if (replace && Same(hash, files[name]) && !Same(name, AppId + ".exe"))
                    unchanged.Add(name);
                else if (replace || new[]{".exe",".dll",".json",".txt"}.Contains(Path.GetExtension(name),StringComparer.OrdinalIgnoreCase))
                    retire.Add(name);
                update(70 + 9 * ++count / (files.Count + prior.Count));
            }
            guard();
            // Keep the application entry point inaccessible while dependencies change.
            foreach (var name in retire.OrderBy(n => Same(n, AppId + ".exe") ? 0 : 1))
            {
                var saved = Under(backup, name);
                Directory.CreateDirectory(Path.GetDirectoryName(saved));
                File.Move(Under(home, name), saved);
                backedUp.Add(name);
            }
            update(83);
            foreach (var name in files.Keys.OrderBy(n => Same(n, AppId + ".exe") ? 1 : 0))
            {
                if (unchanged.Contains(name)) continue;
                var path = Under(home, name);
                var dir = Path.GetDirectoryName(path);
                for (var d = dir; d != null && !Directory.Exists(d) && (Same(d, home) || d.StartsWith(home + "\\",StringComparison.OrdinalIgnoreCase)); d = Path.GetDirectoryName(d)) createdDirs.Add(d);
                Directory.CreateDirectory(dir);
                File.Move(Under(stage, name), path);
                installed.Add(name);
                if (!Matches(path, files[name])) throw new InvalidDataException(path);
            }
            // No fallible installation step follows registration.
            update(99);
            register(size);
        }
        catch (Exception failure)
        {
            var errors = new List<Exception>();
            foreach (var name in installed.AsEnumerable().Reverse())
            {
                try
                {
                    var file = Under(home, name);
                    if (File.Exists(file)) File.Move(file, Under(stage, name));
                }
                catch (Exception e) { errors.Add(e); }
            }
            foreach (var name in backedUp.AsEnumerable().Reverse())
            {
                try { File.Move(Under(backup, name), Under(home, name)); }
                catch (Exception e) { errors.Add(e); }
            }
            foreach (var dir in createdDirs.Distinct().OrderByDescending(d => d.Length))
            {
                try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir, false); }
                catch (IOException) { }
            }
            if (errors.Count != 0)
            {
                keepBackup = true;
                throw new IOException(T(19) + "\n" + backup + "\n" + failure.Message + "\n" + errors[0].Message, failure);
            }
            throw;
        }
        finally
        {
            CleanWork(stage, incoming);
            if (!keepBackup) CleanWork(backup, backedUp.Select(n => Path.Combine(backup, n)).ToArray());
        }
    }

    // Existing Start menu shortcuts and all user settings stay untouched.
    // Only the metadata written here is rolled back if registration fails.
    void Register(long size)
    {
        var values = new Dictionary<string,object> {
            {"DisplayName",Title}, {"DisplayVersion",BuildVersion.Display}, {"Publisher","Viktor (Xuanyu) Liu"},
            {"InstallLocation",Home}, {"DisplayIcon",Target}, {"UninstallString","\"" + RemoveExe + "\""},
            {"NoModify",1}, {"NoRepair",1}, {"EstimatedSize",(int)(size/1024)}
        };
        bool createdLink = false;
        var old = new Dictionary<string,object>();
        var kinds = new Dictionary<string,RegistryValueKind>();
        using (var existing = Registry.CurrentUser.OpenSubKey(ARP))
        {
            if (existing != null)
                foreach (var name in values.Keys)
                {
                    var before = existing.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (before != null) { old[name] = before; kinds[name] = existing.GetValueKind(name); }
                }
        }
        bool touched = false;
        try
        {
            if (!File.Exists(Link))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Link));
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
                dynamic shortcut = shell.CreateShortcut(Link);
                shortcut.TargetPath = Target;
                shortcut.WorkingDirectory = Home;
                shortcut.IconLocation = Target + ",0";
                shortcut.Save();
                createdLink = true;
            }
            else if (!upgrading) throw new IOException(Link);
            using (var key = Registry.CurrentUser.CreateSubKey(ARP))
            {
                touched = true;
                foreach (var pair in values) key.SetValue(pair.Key, pair.Value);
            }
        }
        catch
        {
            try
            {
                if (touched)
                {
                    if (!upgrading) Registry.CurrentUser.DeleteSubKey(ARP, false);
                    else using (var key = Registry.CurrentUser.CreateSubKey(ARP))
                        foreach (var name in values.Keys)
                            if (old.ContainsKey(name)) key.SetValue(name, old[name], kinds[name]);
                            else key.DeleteValue(name, false);
                }
            }
            finally { if (createdLink && File.Exists(Link)) File.Delete(Link); }
            throw;
        }
    }
#else
    static void Remove(Action<int> update)
    {
        var files = Catalog();
        int i = 0;
        var paths = new List<string>();
        foreach (var item in files)
        {
            string file = Under(Home, item.Key);
            if (File.Exists(file) && Matches(file, item.Value)) paths.Add(file);
            update(++i * 70 / files.Count);
        }
        foreach (string file in paths) File.Delete(file);
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
        {
            if (key != null)
            {
                var run = key.GetValue(AppId) as string;
                if (run != null && run.TrimStart().TrimStart('"').StartsWith(Target, StringComparison.OrdinalIgnoreCase))
                    key.DeleteValue(AppId,false);
            }
        }
        if (File.Exists(Link))
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            dynamic shortcut = shell.CreateShortcut(Link);
            if (string.Equals((string)shortcut.TargetPath, Target, StringComparison.OrdinalIgnoreCase)) File.Delete(Link);
        }
        if (File.Exists(RemoveExe) && Matches(RemoveExe, Hash(Self.Location))) File.Delete(RemoveExe);
        TrimDirectories(Home, paths);
        Registry.CurrentUser.DeleteSubKey(ARP, false);
        update(100);
    }

    static string Hash(string file)
    {
        using (var stream = File.OpenRead(file))
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
#endif
}
