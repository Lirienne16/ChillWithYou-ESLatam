using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;

namespace ChillWithYouSpanishInstaller;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
            return RunCommandLine(args);

        ApplicationConfiguration.Initialize();
        Application.Run(new InstallerForm());
        return 0;
    }

    private static int RunCommandLine(string[] args)
    {
        string? resultFile = OptionValue(args, "--result");
        string? translationFile = OptionValue(args, "--translation");
        OperationResult result;
        try
        {
            if (translationFile is not null)
                InstallerCore.TranslationOverride = File.ReadAllBytes(translationFile);

            result = args[0] switch
            {
                "--verify-payloads" => InstallerCore.VerifyEmbeddedPayloads(),
                "--install" when args.Length >= 2 => InstallerCore.Install(args[1]),
                "--uninstall" when args.Length >= 2 => InstallerCore.Uninstall(args[1]),
                "--status" when args.Length >= 2 => InstallerCore.GetStatus(args[1]),
                "--export-zip" when args.Length >= 2 => InstallerCore.ExportManualZip(args[1]),
                _ => new OperationResult(false,
                    "Uso: --status <carpeta> | --install <carpeta> | --uninstall <carpeta> | " +
                    "--export-zip <archivo.zip> | --verify-payloads"),
            };
        }
        catch (Exception ex)
        {
            result = new OperationResult(false, ex.Message);
        }

        if (resultFile is not null)
            ElevatedRunner.WriteResult(resultFile, result);
        Console.WriteLine(result.Message);
        return result.Success ? 0 : 1;
    }

    private static string? OptionValue(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}

internal static class ElevatedRunner
{
    public static OperationResult Run(string command, string root)
    {
        string resultFile = Path.Combine(Path.GetTempPath(), $"cwy_eslatam_{Guid.NewGuid():N}.result");
        string? translationFile = null;
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath ?? Application.ExecutablePath)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            start.ArgumentList.Add(command);
            start.ArgumentList.Add(root);
            start.ArgumentList.Add("--result");
            start.ArgumentList.Add(resultFile);
            if (InstallerCore.TranslationOverride is { } translation)
            {
                translationFile = Path.Combine(Path.GetTempPath(), $"cwy_eslatam_{Guid.NewGuid():N}.json");
                File.WriteAllBytes(translationFile, translation);
                start.ArgumentList.Add("--translation");
                start.ArgumentList.Add(translationFile);
            }

            using var process = Process.Start(start);
            process?.WaitForExit();
            return ReadResult(resultFile)
                ?? new OperationResult(false, "La operación con permisos de administrador no devolvió ningún resultado.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new OperationResult(false,
                "Se canceló la solicitud de permisos. No se cambió nada en la carpeta del juego.");
        }
        finally
        {
            TryDelete(resultFile);
            if (translationFile is not null)
                TryDelete(translationFile);
        }
    }

    public static void WriteResult(string path, OperationResult result)
    {
        var lines = new[] { result.Success ? "1" : "0", ((int)result.State).ToString(), result.Message };
        File.WriteAllLines(path, lines);
    }

    private static OperationResult? ReadResult(string path)
    {
        if (!File.Exists(path))
            return null;
        var lines = File.ReadAllLines(path);
        if (lines.Length < 3)
            return null;
        return new OperationResult(lines[0] == "1",
            string.Join("\n", lines.Skip(2)),
            int.TryParse(lines[1], out int state) ? (InstallState)state : InstallState.Unknown);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}

internal sealed class InstallerForm : Form
{
    private const int WelcomePage = 0;
    private const int FolderPage = 1;
    private const int ReadyPage = 2;
    private const int FinishPage = 3;

    private readonly Panel[] _pages = new Panel[4];
    private readonly TextBox _pathBox = new();
    private readonly Label _folderStatus = new();
    private readonly Label _readyTitle = new();
    private readonly Label _readyBody = new();
    private readonly Label _readySummary = new();
    private readonly Panel _maintenanceOptions = new();
    private readonly RadioButton _repairOption = new();
    private readonly RadioButton _removeOption = new();
    private readonly Label _finishTitle = new();
    private readonly Label _finishBody = new();
    private readonly Label _updateNotice = new();
    private readonly Button _backButton = new();
    private readonly Button _nextButton = new();
    private readonly Button _cancelButton = new();
    private int _pageIndex;
    private InstallState _detectedState;
    private bool _operationRunning;

    public InstallerForm()
    {
        Text = "Asistente de instalación — Chill With You Español Latinoamérica";
        ClientSize = new Size(640, 440);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = SystemColors.Control;
        Font = new Font("Segoe UI", 9F);
        if (Icon.ExtractAssociatedIcon(Application.ExecutablePath) is { } icon)
            Icon = icon;
        Controls.Add(BuildBanner());

        var pageHost = new Panel
        {
            Location = new Point(170, 0),
            Size = new Size(470, 370),
            BackColor = Color.White,
        };
        _pages[WelcomePage] = BuildWelcomePage();
        _pages[FolderPage] = BuildFolderPage();
        _pages[ReadyPage] = BuildReadyPage();
        _pages[FinishPage] = BuildFinishPage();
        foreach (var page in _pages)
            pageHost.Controls.Add(page);
        Controls.Add(pageHost);

        var footer = new Panel
        {
            Location = new Point(0, 370),
            Size = new Size(640, 70),
            BackColor = SystemColors.Control,
        };
        footer.Controls.Add(new Panel
        {
            Location = Point.Empty,
            Size = new Size(640, 1),
            BackColor = SystemColors.ControlDark,
        });
        footer.Controls.Add(new Label
        {
            Text = $"Versión {InstallerCore.ModVersion}",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Location = new Point(12, 28),
        });

        ConfigureWizardButton(_backButton, "< Atrás", new Point(350, 22));
        ConfigureWizardButton(_nextButton, "Siguiente >", new Point(445, 22));
        ConfigureWizardButton(_cancelButton, "Cancelar", new Point(540, 22));
        _backButton.Click += (_, _) => ShowPage(Math.Max(WelcomePage, _pageIndex - 1));
        _nextButton.Click += (_, _) => Next();
        _cancelButton.Click += (_, _) => Close();
        footer.Controls.AddRange([_backButton, _nextButton, _cancelButton]);
        Controls.Add(footer);

        AcceptButton = _nextButton;
        CancelButton = _cancelButton;
        FormClosing += (_, eventArgs) =>
        {
            if (_operationRunning)
                eventArgs.Cancel = true;
        };
        Shown += async (_, _) =>
        {
            ShowPage(WelcomePage);
            await CheckForUpdatesAsync();
        };
    }

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var manifest = await UpdateService.FetchAsync();
            if (manifest is null || IsDisposed)
                return;

            if (UpdateService.HasNewerTranslation(manifest))
            {
                var translation = await UpdateService.DownloadTranslationAsync(manifest.Translation!);
                if (translation is not null && !IsDisposed)
                {
                    InstallerCore.TranslationOverride = translation;
                    _updateNotice.Text = $"Se usará la traducción más reciente ({manifest.Translation!.Version}).";
                    _updateNotice.Visible = true;
                    if (_pageIndex == FolderPage)
                        RefreshFolderStatus();
                }
            }

            if (!UpdateService.HasNewerInstaller(manifest) || IsDisposed)
                return;

            string notes = string.IsNullOrWhiteSpace(manifest.Notes) ? "" : $"\n\n{manifest.Notes}";
            var choice = MessageBox.Show(this,
                $"Hay una nueva versión del asistente: {manifest.Version}.{notes}\n\n" +
                "¿Quieres descargarla y abrirla ahora?",
                "Actualización disponible",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (choice != DialogResult.Yes)
                return;

            _operationRunning = true;
            Enabled = false;
            UseWaitCursor = true;
            string originalTitle = Text;
            var progress = new Progress<int>(percentage =>
                Text = $"Descargando actualización… {percentage}%");
            string installer = await UpdateService.DownloadInstallerAsync(manifest, progress);
            Text = originalTitle;
            UpdateService.Launch(installer);
            _operationRunning = false;
            Close();
        }
        catch (HttpRequestException)
        {
        }
        catch (TaskCanceledException)
        {
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"No se pudo descargar la actualización.\n\n{ex.Message}",
                "Actualización no completada",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        finally
        {
            if (!IsDisposed)
            {
                _operationRunning = false;
                Enabled = true;
                UseWaitCursor = false;
            }
        }
    }

    private Panel BuildBanner()
    {
        var banner = new Panel
        {
            Location = Point.Empty,
            Size = new Size(170, 370),
            BackColor = Color.FromArgb(22, 42, 112),
        };
        banner.Controls.Add(new Label
        {
            Text = "CHILL WITH YOU",
            Font = new Font("Segoe UI", 12F, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(10, 135),
            Size = new Size(150, 28),
        });
        banner.Controls.Add(new Label
        {
            Text = "ESPAÑOL\nLATINOAMÉRICA",
            Font = new Font("Segoe UI", 10F, FontStyle.Bold),
            ForeColor = Color.FromArgb(205, 219, 255),
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.TopCenter,
            Location = new Point(10, 168),
            Size = new Size(150, 48),
        });
        banner.Controls.Add(new Label
        {
            Text = "- por Susumi",
            Font = new Font("Segoe UI", 8.5F),
            ForeColor = Color.FromArgb(183, 200, 244),
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(10, 311),
            Size = new Size(150, 42),
        });
        return banner;
    }

    private Panel BuildWelcomePage()
    {
        var page = CreatePage();
        page.Controls.Add(NewLabel(
            "Bienvenido al Asistente de instalación",
            new Rectangle(22, 24, 420, 34), 16F, FontStyle.Bold));
        page.Controls.Add(NewLabel(
            "Chill With You — Español Latinoamérica",
            new Rectangle(24, 63, 414, 28), 11F, FontStyle.Bold));
        page.Controls.Add(NewLabel(
            "Este asistente instalará la traducción al español latinoamericano.\n\n" +
            "Tus partidas guardadas no se verán afectadas. " +
            "Las actualizaciones de Steam no eliminan este parche.\n\n" +
            "Cierra el juego antes de continuar.",
            new Rectangle(24, 106, 410, 150), 9F));

        var manualLink = new LinkLabel
        {
            Text = "¿Prefieres instalarlo a mano? Guarda el paquete .zip",
            Location = new Point(24, 270),
            Size = new Size(410, 22),
            Font = new Font("Segoe UI", 9F),
        };
        manualLink.LinkClicked += (_, _) => SaveManualZip();
        page.Controls.Add(manualLink);

        page.Controls.Add(NewLabel(
            "Para continuar, haz clic en Siguiente.",
            new Rectangle(24, 318, 410, 24), 9F));
        return page;
    }

    private Panel BuildFolderPage()
    {
        var page = CreatePage();
        page.Controls.Add(NewLabel(
            "Selecciona la carpeta del juego",
            new Rectangle(22, 22, 420, 34), 15F, FontStyle.Bold));
        page.Controls.Add(NewLabel(
            "Elige la carpeta que contiene «Chill With You.exe».",
            new Rectangle(24, 64, 414, 25), 9F));
        page.Controls.Add(NewLabel("Carpeta de instalación:", new Rectangle(24, 112, 410, 22), 9F));

        _pathBox.Location = new Point(24, 137);
        _pathBox.Size = new Size(315, 25);
        _pathBox.Text = InstallerCore.FindGameDirectory() ?? "";
        _pathBox.TextChanged += (_, _) => RefreshFolderStatus();
        page.Controls.Add(_pathBox);

        var browseButton = new Button
        {
            Text = "Examinar…",
            Location = new Point(348, 135),
            Size = new Size(92, 28),
            UseVisualStyleBackColor = true,
        };
        browseButton.Click += (_, _) => Browse();
        page.Controls.Add(browseButton);

        _folderStatus.Location = new Point(24, 187);
        _folderStatus.Size = new Size(414, 58);
        _folderStatus.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        page.Controls.Add(_folderStatus);

        _updateNotice.Location = new Point(24, 250);
        _updateNotice.Size = new Size(414, 24);
        _updateNotice.ForeColor = Color.FromArgb(22, 42, 112);
        _updateNotice.Visible = false;
        page.Controls.Add(_updateNotice);

        page.Controls.Add(NewLabel(
            "Si Windows pide permiso de administrador, es solo para escribir en la carpeta del juego.",
            new Rectangle(24, 282, 414, 42), 8.5F));
        return page;
    }

    private Panel BuildReadyPage()
    {
        var page = CreatePage();
        _readyTitle.Location = new Point(22, 22);
        _readyTitle.Size = new Size(420, 36);
        _readyTitle.Font = new Font("Segoe UI", 15F, FontStyle.Bold);
        _readyBody.Location = new Point(24, 72);
        _readyBody.Size = new Size(414, 68);
        _readySummary.Location = new Point(24, 265);
        _readySummary.Size = new Size(414, 58);
        _readySummary.ForeColor = SystemColors.GrayText;

        _maintenanceOptions.Location = new Point(24, 145);
        _maintenanceOptions.Size = new Size(400, 94);
        _maintenanceOptions.BackColor = Color.White;
        _repairOption.Text = "Reparar la traducción";
        _repairOption.Location = new Point(10, 10);
        _repairOption.Size = new Size(260, 24);
        _removeOption.Text = "Desinstalar la traducción";
        _removeOption.Location = new Point(10, 46);
        _removeOption.Size = new Size(350, 24);
        _repairOption.CheckedChanged += (_, _) => UpdateReadyButton();
        _removeOption.CheckedChanged += (_, _) => UpdateReadyButton();
        _maintenanceOptions.Controls.AddRange([_repairOption, _removeOption]);

        page.Controls.AddRange([_readyTitle, _readyBody, _maintenanceOptions, _readySummary]);
        return page;
    }

    private Panel BuildFinishPage()
    {
        var page = CreatePage();
        _finishTitle.Location = new Point(22, 24);
        _finishTitle.Size = new Size(420, 70);
        _finishTitle.Font = new Font("Segoe UI", 16F, FontStyle.Bold);
        _finishBody.Location = new Point(24, 100);
        _finishBody.Size = new Size(414, 200);
        page.Controls.AddRange([_finishTitle, _finishBody]);
        page.Controls.Add(NewLabel(
            "Haz clic en Finalizar para cerrar el asistente.",
            new Rectangle(24, 318, 410, 24), 9F));
        return page;
    }

    private static Panel CreatePage() => new()
    {
        Dock = DockStyle.Fill,
        BackColor = Color.White,
        Visible = false,
    };

    private static Label NewLabel(string text, Rectangle bounds, float size, FontStyle style = FontStyle.Regular) => new()
    {
        Text = text,
        Bounds = bounds,
        Font = new Font("Segoe UI", size, style),
    };

    private static void ConfigureWizardButton(Button button, string text, Point location)
    {
        button.Text = text;
        button.Location = location;
        button.Size = new Size(88, 28);
        button.UseVisualStyleBackColor = true;
    }

    private void SaveManualZip()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Guardar paquete para instalación manual",
            FileName = $"ChillWithYou_ESLatam_{InstallerCore.ModVersion}_manual.zip",
            Filter = "Archivo ZIP (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        var result = InstallerCore.ExportManualZip(dialog.FileName);
        if (!result.Success)
        {
            MessageBox.Show(this, result.Message, "No se pudo guardar el paquete",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        var open = MessageBox.Show(this,
            "Paquete guardado. Dentro encontrarás «LEEME.txt» con los pasos.\n\n" +
            "¿Quieres abrir la carpeta donde se guardó?",
            "Paquete listo", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (open == DialogResult.Yes)
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{dialog.FileName}\"") { UseShellExecute = true });
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Selecciona la carpeta que contiene Chill With You.exe",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_pathBox.Text) ? _pathBox.Text : "",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _pathBox.Text = dialog.SelectedPath;
    }

    private void RefreshFolderStatus()
    {
        var result = InstallerCore.GetStatus(_pathBox.Text);
        _folderStatus.Text = result.Message;
        _folderStatus.ForeColor = result.State == InstallState.Unknown ? Color.DarkRed : Color.DarkGreen;
        if (_pageIndex == FolderPage)
            _nextButton.Enabled = result.State != InstallState.Unknown;
    }

    private void ShowPage(int index)
    {
        _pageIndex = index;
        for (var i = 0; i < _pages.Length; i++)
            _pages[i].Visible = i == index;

        _backButton.Enabled = index is FolderPage or ReadyPage;
        _cancelButton.Visible = index != FinishPage;
        _nextButton.Enabled = true;
        _nextButton.Text = index switch
        {
            ReadyPage => "Instalar",
            FinishPage => "Finalizar",
            _ => "Siguiente >",
        };

        if (index == FolderPage)
            RefreshFolderStatus();
        else if (index == ReadyPage)
            ConfigureReadyPage();
    }

    private void Next()
    {
        switch (_pageIndex)
        {
            case WelcomePage:
                ShowPage(FolderPage);
                break;
            case FolderPage:
            {
                var status = InstallerCore.GetStatus(_pathBox.Text);
                if (status.State == InstallState.Unknown)
                {
                    MessageBox.Show(this, status.Message, "Carpeta no válida",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _detectedState = status.State;
                ShowPage(ReadyPage);
                break;
            }
            case ReadyPage:
                RunOperation();
                break;
            case FinishPage:
                Close();
                break;
        }
    }

    private void ConfigureReadyPage()
    {
        var status = InstallerCore.GetStatus(_pathBox.Text);
        if (status.State == InstallState.Unknown)
        {
            ShowPage(FolderPage);
            return;
        }
        _detectedState = status.State;
        _maintenanceOptions.Visible = status.State == InstallState.Installed;
        _readySummary.Text = $"Carpeta seleccionada:\n{_pathBox.Text}";

        switch (status.State)
        {
            case InstallState.Original:
                _readyTitle.Text = "Listo para instalar";
                _readyBody.Text = status.Message;
                _nextButton.Text = "Instalar";
                break;
            case InstallState.UpdateAvailable:
                _readyTitle.Text = "Listo para actualizar";
                _readyBody.Text = status.Message;
                _nextButton.Text = "Actualizar";
                break;
            case InstallState.Installed:
                _readyTitle.Text = "Mantenimiento del mod";
                _readyBody.Text = "La traducción ya está instalada. Selecciona la operación que deseas realizar:";
                if (!_repairOption.Checked && !_removeOption.Checked)
                    _repairOption.Checked = true;
                UpdateReadyButton();
                break;
        }
    }

    private void UpdateReadyButton()
    {
        if (_pageIndex == ReadyPage && _detectedState == InstallState.Installed)
            _nextButton.Text = _removeOption.Checked ? "Desinstalar" : "Reparar";
    }

    private void RunOperation()
    {
        var uninstall = _detectedState == InstallState.Installed && _removeOption.Checked;
        _operationRunning = true;
        Enabled = false;
        UseWaitCursor = true;
        Application.DoEvents();

        OperationResult result;
        try
        {
            result = uninstall ? InstallerCore.Uninstall(_pathBox.Text) : InstallerCore.Install(_pathBox.Text);
            if (result.NeedsElevation)
            {
                UseWaitCursor = false;
                var ask = MessageBox.Show(this,
                    "Windows no deja escribir en la carpeta del juego sin permiso de administrador.\n\n" +
                    "A continuación Windows te pedirá ese permiso. Solo se usará para copiar " +
                    "(o quitar) los archivos de la traducción en esa carpeta.",
                    "Se necesita permiso", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                result = ask == DialogResult.OK
                    ? ElevatedRunner.Run(uninstall ? "--uninstall" : "--install", _pathBox.Text)
                    : new OperationResult(false, "No se cambió nada en la carpeta del juego.");
            }
        }
        finally
        {
            UseWaitCursor = false;
            Enabled = true;
            _operationRunning = false;
        }

        if (!result.Success)
        {
            MessageBox.Show(this, result.Message, "No se pudo completar la operación",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            ConfigureReadyPage();
            return;
        }

        _finishTitle.Text = uninstall ? "Desinstalación completada" : "Instalación completada";
        _finishBody.Text = result.Message + (uninstall
            ? "\n\nPuedes volver a instalar el mod cuando quieras con este mismo asistente."
            : "\n\nYa puedes iniciar Chill With You. La primera vez se pondrá en español solo.");
        ShowPage(FinishPage);
    }
}
