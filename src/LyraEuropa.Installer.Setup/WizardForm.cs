using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// The installation wizard: Language, Scope (for me or for all users), License, Directory, Progress, Complete for a
/// first installation;
/// Maintenance (update, repair or uninstall) when the product is already there. The operation runs on
/// a background thread; this form only follows its progress.
/// </summary>
internal sealed class WizardForm : Form
{
    private static readonly Font ButtonFont = new("Segoe UI", 9f);

    private readonly SetupSession _session;
    private readonly SetupCommandLine _commandLine;
    private readonly IReadOnlyList<string> _arguments;
    private readonly bool _askScope;
    private readonly bool _elevated = Elevation.IsElevated();
    private readonly WizardText _text;
    private readonly WizardPages _pages;
    private readonly ProgressAnimator _animator;
    private readonly InstallChoices _choices;
    private readonly Button _back;
    private readonly Button _next;
    private readonly Button _cancel;
    private readonly Icon? _icon;
    private WizardPage _page;
    private WizardPage _startPage;
    private SetupAction _action = SetupAction.Install;
    private bool _busy;

    public WizardForm(SetupSession session, SetupCommandLine commandLine, IReadOnlyList<string> arguments)
    {
        _session = session;
        _commandLine = commandLine;
        _arguments = arguments;
        _text = new WizardText(session.Config.ProductName);
        // Asked only for a first installation whose context the command line left open; "for me only" is preselected.
        _askScope = session.Scope is null;
        _choices = session.InitialChoices(session.Scope ?? InstallScope.PerUser);
        // A folder given on the command line is where the wizard starts: from there, the folder shown is the one used.
        _choices.InstallFolder = _choices.TargetFolder(commandLine.Properties);
        commandLine.Properties.Remove(InstallChoices.InstallFolderProperty);

        // Every position and size below is written for 96 dpi: without this reference, only the texts would grow on a
        // display set to 150 % or 200 %, and they would be cut.
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = DesignDimensions(commandLine.RenderDpi);
        ClientSize = new Size(500, 380);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = SystemColors.Control;
        _icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Icon = _icon;

        var content = new Panel { Location = Point.Empty, Size = new Size(ClientSize.Width, 318), BackColor = SystemColors.Window };
        Controls.Add(content);
        Controls.Add(new Label { Location = new Point(0, 318), Size = new Size(ClientSize.Width, 1), BackColor = Color.FromArgb(200, 200, 200) });
        _cancel = AddButton(ClientSize.Width - 100, OnCancel);
        _next = AddButton(ClientSize.Width - 210, OnNext);
        _back = AddButton(ClientSize.Width - 320, OnBack);

        _pages = new WizardPages(content, session.Config, session.LicensePath);
        ResumeLayout(performLayout: true);
        _animator = new ProgressAnimator(RenderProgress, () => ShowPage(WizardPage.Complete));
        WireControls();
        LoadChoices();
        ApplyLanguage();
        // A run started again with administrator rights already knows its language: it goes on past the first pages.
        ShowPage(session.Mode != SetupMode.Install ? WizardPage.Maintenance
            : commandLine.Language is not null && !_askScope ? PageAfterScope() : WizardPage.Language);
    }

    /// <summary>Exit code of the setup program: the Windows Installer result, 1602 when cancelled.</summary>
    public int ExitCode { get; private set; } = (int)MsiApi.UserExit;

    /// <summary>
    /// Writes every page, in French and in English, to PNG files, and what <see cref="LayoutCheck"/> finds on them to
    /// <c>layout.txt</c> (empty when every page is sound). With <c>/render-dpi</c>, as on a display of that density.
    /// </summary>
    public static void RenderPages(SetupSession session, SetupCommandLine commandLine, string folder)
    {
        Directory.CreateDirectory(folder);
        using var form = new WizardForm(session, commandLine, Array.Empty<string>()) { StartPosition = FormStartPosition.Manual, Location = new Point(-10000, -10000) };
        if (commandLine.RenderDpi is int dpi)
        {
            ScaleFonts(form, dpi / form.CurrentAutoScaleDimensions.Width);
        }

        form.Show();
        var problems = new List<string>();
        foreach (bool french in new[] { true, false })
        {
            form._pages.LanguageBox.SelectedIndex = french ? 0 : 1;
            foreach (WizardPage page in Enum.GetValues(typeof(WizardPage)))
            {
                form.ShowPage(page);
                form.Refresh();
                Save($"{(int)page}-{page}");
            }

            form.ShowFailure(MsiCommandLines.InstallFailure, session.Log.FilePath);
            form.Refresh();
            Save($"{(int)WizardPage.Complete}-Failed");
            form.SetCompleteText(form._text.CompleteHeader, form._text.CompleteInfo, launch: true);

            void Save(string name)
            {
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                string page = $"{(french ? "fr" : "en")}-{name}";
                bitmap.Save(Path.Combine(folder, page + ".png"), ImageFormat.Png);
                problems.AddRange(LayoutCheck.Problems(form).Select(problem => $"{page}: {problem}"));
            }
        }

        File.WriteAllLines(Path.Combine(folder, "layout.txt"), problems);

        form._busy = false;
        form.Close();
    }

    // The density the layout is written for. To render for another display, the same scaling runs from a reference that
    // gives its ratio on this one.
    private SizeF DesignDimensions(int? renderDpi)
    {
        const float design = 96f;
        float reference = renderDpi is int dpi ? design * CurrentAutoScaleDimensions.Width / dpi : design;
        return new SizeF(reference, reference);
    }

    // On a real display of that density Windows itself draws the point sizes larger.
    private static void ScaleFonts(Control control, float ratio)
    {
        foreach (Control child in control.Controls)
        {
            ScaleFonts(child, ratio);
        }

        control.Font = new Font(control.Font.FontFamily, control.Font.Size * ratio, control.Font.Style);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // The operation cannot be abandoned half-way: the window stays until Windows Installer is done.
        e.Cancel = _busy;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animator.Dispose();
            _icon?.Dispose();
        }

        base.Dispose(disposing);
    }

    private Button AddButton(int x, EventHandler handler)
    {
        var button = new Button { Font = ButtonFont, Size = new Size(100, 30), Location = new Point(x, 335), FlatStyle = FlatStyle.System };
        button.Click += handler;
        Controls.Add(button);
        return button;
    }

    private void WireControls()
    {
        _pages.LanguageBox.SelectedIndexChanged += (_, _) => ApplyLanguage();
        _pages.AcceptBox.CheckedChanged += (_, _) => UpdateButtons();
        _pages.FolderBox.TextChanged += (_, _) => UpdateButtons();
        _pages.RepairChoice.CheckedChanged += (_, _) => UpdateButtons();
        _pages.ForAllChoice.CheckedChanged += (_, _) => OnScopeChanged();
        _pages.BrowseButton.Click += OnBrowse;
        _pages.LogLink.LinkClicked += (_, _) => OpenLog();
        _session.ProgressChanged += percent => SafeInvoke(() => _animator.Report(percent));
        _session.ApplicationStillOpen = () => (RunningAnswer)Invoke(new Func<RunningAnswer>(AskAboutRunningApplication));
        _session.Message += message => SafeInvoke(() => _pages.Log.AppendText(message.TrimEnd() + Environment.NewLine));
    }

    private void LoadChoices()
    {
        _pages.LanguageBox.SelectedIndex = (_commandLine.Language ?? _choices.Language) == "en" ? 1 : 0;
        _pages.FolderBox.Text = _choices.InstallFolder;
        foreach ((SetupOption option, CheckBox box) in _pages.OptionBoxes)
        {
            box.Checked = _choices.Options.TryGetValue(option.Property, out bool value) ? value : option.DefaultChecked;
        }
    }

    private void SaveChoices()
    {
        _choices.Language = _text.French ? "fr" : "en";
        _choices.InstallFolder = _pages.FolderBox.Text.Trim();
        foreach ((SetupOption option, CheckBox box) in _pages.OptionBoxes)
        {
            _choices.Options[option.Property] = box.Checked;
        }
    }

    private void ApplyLanguage()
    {
        _text.French = _pages.LanguageBox.SelectedIndex == 0;
        Text = _text.Title;
        _pages.ApplyText(_text);
        ApplyMaintenanceText();
        UpdateButtons();
    }

    private void ApplyMaintenanceText()
    {
        string installed = _session.Installed?.Version ?? string.Empty;
        string version = _session.Config.ProductVersion;
        bool upgrade = _session.Mode is SetupMode.Upgrade or SetupMode.SameVersion;
        _pages.MaintenanceHeader.Text = upgrade ? _text.MaintenanceHeaderUpdate(installed) : _text.MaintenanceHeader;
        _pages.RepairChoice.Text = upgrade ? _text.Update : _text.Repair;
        _pages.RepairInfo.Text = _session.Mode switch
        {
            SetupMode.Upgrade => _text.UpdateInfo(version),
            SetupMode.SameVersion => _text.SameVersionInfo(version),
            SetupMode.Downgrade => _text.DowngradeBlocked(version, installed),
            _ => _text.RepairInfo,
        };
        _pages.RepairChoice.Enabled = _session.Mode != SetupMode.Downgrade;
    }

    private void ShowPage(WizardPage page)
    {
        _page = page;
        _pages.Show(page);
        if (page == WizardPage.Complete)
        {
            _pages.LogLink.Visible = File.Exists(_session.Log.FilePath);
        }

        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool wizardPage = _page is WizardPage.Language or WizardPage.Scope or WizardPage.License or WizardPage.Directory or WizardPage.Maintenance;
        _back.Visible = _page is WizardPage.Scope or WizardPage.License or WizardPage.Directory;
        _next.Visible = wizardPage;
        _next.Enabled = _page switch
        {
            WizardPage.License => _pages.AcceptBox.Checked,
            // The same test as a recorded folder: a drive or share root (C:\, C:\..) cannot be chosen.
            WizardPage.Directory => InstallChoices.IsUsableInstallFolder(_pages.FolderBox.Text.Trim()),
            WizardPage.Maintenance => SetupDecision.CanProceed(_session.Mode, _pages.UninstallChoice.Checked),
            _ => true,
        };
        _next.Text = NextText();
        _back.Text = _text.Back;
        _cancel.Text = _page == WizardPage.Complete ? _text.Close : _text.Cancel;
        _cancel.Enabled = _page != WizardPage.Progress;
        // Enter triggers the primary button (Next/Install/Finish), Escape the Cancel/Close button.
        AcceptButton = _next.Visible ? _next : _cancel;
        CancelButton = _cancel.Enabled ? _cancel : null;
        SetShield(_next, _page == WizardPage.Scope && SetupDecision.NeedsElevation(ChosenScope(), _elevated));
    }

    private string NextText() => _page switch
    {
        WizardPage.Directory => _text.Install,
        WizardPage.Maintenance when _pages.UninstallChoice.Checked => _text.Uninstall,
        WizardPage.Maintenance => _pages.RepairChoice.Text,
        _ => _text.Next,
    };

    private void OnNext(object? sender, EventArgs e)
    {
        switch (_page)
        {
            case WizardPage.Language:
                ShowPage(_askScope ? WizardPage.Scope : PageAfterScope());
                break;
            case WizardPage.Scope:
                ChooseScope();
                break;
            case WizardPage.License:
                ShowPage(WizardPage.Directory);
                break;
            case WizardPage.Directory:
                SaveChoices();
                Begin(SetupAction.Install);
                break;
            case WizardPage.Maintenance:
                Begin(_pages.UninstallChoice.Checked ? SetupAction.Uninstall
                    : _session.Mode == SetupMode.Repair ? SetupAction.Repair : SetupAction.Install);
                break;
        }
    }

    private void OnBack(object? sender, EventArgs e)
    {
        if (_page == WizardPage.Directory && _pages.HasLicense)
        {
            ShowPage(WizardPage.License);
        }
        else if (_page is WizardPage.License or WizardPage.Directory)
        {
            ShowPage(_askScope ? WizardPage.Scope : WizardPage.Language);
        }
        else if (_page == WizardPage.Scope)
        {
            ShowPage(WizardPage.Language);
        }
    }

    private WizardPage PageAfterScope() => _pages.HasLicense ? WizardPage.License : WizardPage.Directory;

    private InstallScope ChosenScope() => _pages.ForAllChoice.Checked ? InstallScope.PerMachine : InstallScope.PerUser;

    // The suggested folder follows the context, unless the user already typed another one: a folder recorded for the
    // current user is never carried into an installation for all users.
    private void OnScopeChanged()
    {
        InstallScope chosen = ChosenScope();
        InstallScope other = chosen == InstallScope.PerUser ? InstallScope.PerMachine : InstallScope.PerUser;
        if (string.Equals(_pages.FolderBox.Text.Trim(), _session.InitialChoices(other).InstallFolder, StringComparison.OrdinalIgnoreCase))
        {
            _pages.FolderBox.Text = _session.InitialChoices(chosen).InstallFolder;
        }

        UpdateButtons();
    }

    // For all users without administrator rights: this setup runs again elevated, from the page after this one, and
    // this window waits hidden to return its exit code. A declined prompt, or a failure to start, brings the choice back.
    private void ChooseScope()
    {
        InstallScope chosen = ChosenScope();
        if (!SetupDecision.NeedsElevation(chosen, _elevated))
        {
            _session.Scope = chosen;
            ShowPage(PageAfterScope());
            return;
        }

        List<string> arguments = SetupCommandLine.ForElevation(_arguments, _text.French ? "fr" : "en", _session.Log.FilePath);
        Hide();
        Task.Run(() => Elevation.Relaunch(arguments))
            .ContinueWith(task => SafeInvoke(() => OnElevatedRunDone(task)));
    }

    private void OnElevatedRunDone(Task<int?> task)
    {
        (int? code, string problem) = ElevatedRun.Read(task, _session.Log, _text);
        if (code is int elevatedExitCode)
        {
            ExitCode = elevatedExitCode;
            Close();
            return;
        }

        Show();
        MessageBox.Show(this, problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    // The UAC shield on a button whose action asks for administrator rights.
    private static void SetShield(Button button, bool shield)
    {
        const int SetShieldMessage = 0x160C;
        SendMessage(button.Handle, SetShieldMessage, IntPtr.Zero, shield ? (IntPtr)1 : IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private void Begin(SetupAction action)
    {
        if (_session.FileInTheWay(action, _choices, _commandLine.Properties) is string file)
        {
            MessageBox.Show(this, _text.FileInTheWay(file), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _action = action;
        _startPage = _page;
        _pages.ProgressHeader.Text = action switch
        {
            SetupAction.Uninstall => _text.Uninstalling,
            SetupAction.Repair => _text.Repairing,
            _ when _session.Mode != SetupMode.Install => _text.Updating,
            _ => _text.ProgressHeader,
        };
        _pages.Log.Clear();
        _busy = true;
        ShowPage(WizardPage.Progress);
        _animator.Start();
        Task.Run(() => _session.Run(action, _choices, _commandLine.Properties))
            .ContinueWith(task => SafeInvoke(() => Finish(task)));
    }

    // "No" is preselected: closing the application by hand loses nothing.
    private RunningAnswer AskAboutRunningApplication() =>
        MessageBox.Show(this, _text.ApplicationStillOpen, Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) switch
        {
            DialogResult.Yes => RunningAnswer.ForceClose,
            DialogResult.No => RunningAnswer.CheckAgain,
            _ => RunningAnswer.Cancel,
        };

    private void Finish(Task<uint> task)
    {
        _busy = false;
        Exception? failure = task.Exception?.GetBaseException();
        uint result = failure is null ? task.Result : MsiCommandLines.FailureCode(failure);
        ExitCode = (int)result;
        if (result == MsiApi.UserExit)
        {
            // Stopped by the user before anything was changed: back to the page that started the operation.
            _animator.Stop();
            ShowPage(_startPage);
            return;
        }

        if (!MsiCommandLines.IsSuccess(result))
        {
            _animator.Stop();
            bool logged = failure is null ? File.Exists(_session.Log.FilePath) : _session.Log.WriteFailure(failure);
            string? logPath = logged ? _session.Log.FilePath : null;
            MessageBox.Show(this, _text.FailedHeader + "\n" + _text.Failed(result, failure?.Message, logPath), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            ShowFailure(result, logPath);
            return;
        }

        (string header, string info) = _action switch
        {
            SetupAction.Uninstall => (_text.UninstallComplete, _text.UninstallCompleteInfo),
            SetupAction.Repair => (_text.RepairComplete, _text.RepairCompleteInfo),
            _ when _session.Mode != SetupMode.Install => (_text.UpdateComplete, _text.UpdateCompleteInfo),
            _ => (_text.CompleteHeader, _text.CompleteInfo),
        };
        bool restart = MsiCommandLines.RestartRequired(result);
        if (restart)
        {
            info += Environment.NewLine + Environment.NewLine + _text.RestartRequired;
        }

        SetCompleteText(header, info, launch: _action != SetupAction.Uninstall && !restart);
        _animator.Finish();
    }

    // The cause was in the message box; the page keeps the code and the path of the log.
    private void ShowFailure(uint code, string? logPath)
    {
        SetCompleteText(_text.FailedHeader, _text.Failed(code, null, logPath), launch: false);
        ShowPage(WizardPage.Complete);
    }

    private void SetCompleteText(string header, string info, bool launch)
    {
        _pages.CompleteHeader.Text = header;
        _pages.CompleteInfo.Text = info;
        // Without the launch box, its room goes to the text: a failure gives the path of the log on several lines.
        // Measured between the controls themselves, which follow the density of the display.
        _pages.CompleteInfo.Height = (launch ? _pages.LaunchBox.Top : _pages.LogLink.Top) - _pages.CompleteInfo.Top;
        _pages.LaunchBox.Visible = launch;
        _pages.LaunchBox.Checked = launch;
    }

    private void OnCancel(object? sender, EventArgs e)
    {
        if (_page == WizardPage.Complete && _pages.LaunchBox.Visible && _pages.LaunchBox.Checked)
        {
            _session.LaunchProduct();
        }

        Close();
    }

    private void OnBrowse(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog { SelectedPath = _pages.FolderBox.Text, ShowNewFolderButton = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _pages.FolderBox.Text = TargetFolder.ForPicked(dialog.SelectedPath, _session.Config.InstallDirectory.Last());
        }
    }

    private void OpenLog()
    {
        // Opened through the user's shell (explorer.exe), not as a child of this possibly elevated process: only the .log the setup itself named.
        string path = _session.Log.FilePath;
        if (File.Exists(path) && string.Equals(Path.GetExtension(path), ".log", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo(WindowsPrograms.Explorer, $"\"{path}\"") { UseShellExecute = false })?.Dispose();
        }
    }

    private void RenderProgress(int? percent)
    {
        _pages.Bar.Style = percent is null ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        _pages.Bar.Value = percent ?? 0;
        _pages.Status.Text = percent is null ? string.Empty : $"{percent} %";
    }

    private void SafeInvoke(Action action)
    {
        if (IsHandleCreated && !IsDisposed)
        {
            BeginInvoke(action);
        }
    }
}
