using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ChillWithYouSpanishInstaller;

internal enum InstallState
{
    Unknown,
    Original,
    Installed,
    UpdateAvailable,
}

internal sealed record OperationResult(
    bool Success,
    string Message,
    InstallState State = InstallState.Unknown,
    bool NeedsElevation = false);

internal static class InstallerCore
{
    public const string ModVersion = "1.0";
    public const string GameExe = "Chill With You.exe";
    private const string LegacyMarkerName = "ChillWithYou_ESLatam.mod.json";
    private const string MarkerRelative = @"BepInEx\plugins\ChillWithYou_ESLatam\instalacion.json";
    private static readonly string[] ObsoleteRootFiles = ["changelog.txt", ".doorstop_version"];
    private const string ManualFolder = "Copiar en la carpeta del juego";
    private const string LegacyBackupSuffix = ".eslatam.original";
    private const string AssemblyRelative = @"Chill With You_Data\Managed\Assembly-CSharp.dll";
    private const string PluginFolderRelative = @"BepInEx\plugins\ChillWithYou_ESLatam";
    private const string PluginFileName = "ChillWithYou.ESLatam.dll";
    private const string TranslationFileName = "es_latam.json";
    private const string PluginConfigRelative = @"BepInEx\config\susumi.chillwithyou.eslatam.cfg";
    private const string BepInExCoreRelative = @"BepInEx\core\BepInEx.dll";
    private const string BepInEx6CoreRelative = @"BepInEx\core\BepInEx.Core.dll";
    private const string DoorstopRelative = "winhttp.dll";

    private const string BepInExResource = "SusumiMod.BepInEx";
    private const string PluginResource = "SusumiMod.Plugin";
    private const string TranslationResource = "SusumiMod.Translations";

    public static byte[]? TranslationOverride { get; set; }

    private static byte[] ReadResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"Falta el recurso integrado {name}.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static byte[] TranslationBytes() => TranslationOverride ?? ReadResource(TranslationResource);

    public static Dictionary<string, string> ParseTranslation(byte[] json) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(json)
        ?? throw new InvalidDataException("La traducción está vacía.");

    public static OperationResult VerifyEmbeddedPayloads()
    {
        try
        {
            var translations = ParseTranslation(TranslationBytes());
            if (translations.Count < 1000 || translations.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null))
                return new(false, "La traducción integrada no pasó la verificación.");

            byte[] plugin = ReadResource(PluginResource);
            var pluginName = AssemblyName.GetAssemblyName(WriteTemp(plugin, ".dll"));
            using var bepinex = new ZipArchive(new MemoryStream(ReadResource(BepInExResource)), ZipArchiveMode.Read);
            if (bepinex.GetEntry("winhttp.dll") is null || bepinex.GetEntry("BepInEx/core/BepInEx.dll") is null)
                return new(false, "El paquete de BepInEx integrado está incompleto.");

            return new(true,
                $"Traducción integrada verificada: {translations.Count} textos. " +
                $"Plugin {pluginName.Name} {pluginName.Version}. BepInEx: {bepinex.Entries.Count} archivos.");
        }
        catch (Exception ex)
        {
            return new(false, $"No se pudo verificar el contenido integrado: {ex.Message}");
        }
    }

    private static string WriteTemp(byte[] content, string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), $"cwy_eslatam_{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(path, content);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { File.Delete(path); } catch { } };
        return path;
    }

    public static string? FindGameDirectory()
    {
        var candidates = new List<string>
        {
            AppContext.BaseDirectory,
            Environment.CurrentDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Steam", "steamapps", "common", "Chill with You Lo-Fi Story"),
        };

        try
        {
            var steamPath = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                candidates.Add(Path.Combine(steamPath, "steamapps", "common", "Chill with You Lo-Fi Story"));
                var libraries = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
                if (File.Exists(libraries))
                {
                    foreach (Match match in Regex.Matches(File.ReadAllText(libraries), "\\\"path\\\"\\s+\\\"([^\\\"]+)\\\""))
                    {
                        var library = match.Groups[1].Value.Replace("\\\\", "\\");
                        candidates.Add(Path.Combine(library, "steamapps", "common", "Chill with You Lo-Fi Story"));
                    }
                }
            }
        }
        catch
        {
        }

        return candidates.Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(path => File.Exists(Path.Combine(path, GameExe)));
    }

    private static OperationResult ValidateRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return new(false, "Selecciona una carpeta válida del juego.");
        root = Path.GetFullPath(root);
        if (!File.Exists(Path.Combine(root, GameExe)))
            return new(false, $"No se encontró «{GameExe}» en esa carpeta.");
        if (!File.Exists(Target(root, AssemblyRelative)))
            return new(false, "La instalación del juego está incompleta. Verifica sus archivos en Steam.");
        if (File.Exists(Target(root, BepInEx6CoreRelative)) && !File.Exists(Target(root, BepInExCoreRelative)))
            return new(false, "Esta carpeta tiene BepInEx 6, y el mod necesita BepInEx 5. " +
                "Quita BepInEx 6 o usa la instalación manual con el .zip.");
        return new(true, "Carpeta válida.");
    }

    private static bool IsGameRunning() =>
        Process.GetProcessesByName("Chill With You").Length > 0 ||
        Process.GetProcessesByName("ChillWithYou").Length > 0;

    public static OperationResult GetStatus(string root)
    {
        try
        {
            var validation = ValidateRoot(root);
            if (!validation.Success)
                return validation;
            root = Path.GetFullPath(root);

            var marker = ReadMarker(root);
            if (marker is { Legacy: true })
                return new(true, "Se encontró una versión anterior del mod que modificaba archivos del juego. Se cambiará por la nueva.",
                    InstallState.UpdateAvailable);

            bool pluginPresent = File.Exists(PluginPath(root)) && File.Exists(TranslationPath(root));
            bool loaderPresent = File.Exists(Target(root, BepInExCoreRelative)) && File.Exists(Target(root, DoorstopRelative));
            if (!pluginPresent)
                return new(true, loaderPresent
                    ? "Juego compatible. Ya tienes BepInEx; solo se agregará la traducción."
                    : "Juego compatible. Todo listo para instalar.", InstallState.Original);
            if (!loaderPresent)
                return new(true, "Falta BepInEx, el cargador del mod. Puedes repararlo con un clic.", InstallState.UpdateAvailable);

            bool upToDate = !File.Exists(Path.Combine(root, LegacyMarkerName)) &&
                            HashFile(PluginPath(root)) == Hash(ReadResource(PluginResource)) &&
                            HashFile(TranslationPath(root)) == Hash(TranslationBytes());
            return upToDate
                ? new(true, "Traducción instalada y lista para usar.", InstallState.Installed)
                : new(true, "Hay una versión más reciente de la traducción lista para instalar.", InstallState.UpdateAvailable);
        }
        catch (Exception ex)
        {
            return new(false, $"No se pudo comprobar la instalación: {ex.Message}");
        }
    }

    public static OperationResult Install(string root)
    {
        try
        {
            var validation = ValidateRoot(root);
            if (!validation.Success)
                return validation;
            root = Path.GetFullPath(root);
            if (IsGameRunning())
                return new(false, "Cierra Chill With You antes de instalar la traducción.");

            var payloadCheck = VerifyEmbeddedPayloads();
            if (!payloadCheck.Success)
                return payloadCheck;

            var previous = ReadMarker(root);
            bool migrated = false;
            if (previous is { Legacy: true })
            {
                RemoveLegacyPatch(root);
                migrated = true;
                previous = null;
            }

            bool loaderPresent = File.Exists(Target(root, BepInExCoreRelative)) && File.Exists(Target(root, DoorstopRelative));
            bool loaderOwned = previous?.BepInExInstalledByMod ?? !loaderPresent;
            var loaderFiles = new List<string>();
            if (loaderOwned)
            {
                loaderFiles = ExtractBepInEx(root);
                var leftovers = (previous?.BepInExFiles ?? []).Concat(ObsoleteRootFiles)
                    .Except(loaderFiles, StringComparer.OrdinalIgnoreCase);
                foreach (var leftover in leftovers)
                    DeleteFile(Target(root, leftover));
            }

            WriteFileAtomic(PluginPath(root), ReadResource(PluginResource));
            WriteFileAtomic(TranslationPath(root), TranslationBytes());

            var marker = new ModMarker
            {
                Mod = "Chill With You — Español (Latinoamérica)",
                Version = ModVersion,
                Author = "Susumi",
                Mode = "bepinex-plugin",
                InstalledUtc = DateTime.UtcNow,
                Translations = ParseTranslation(TranslationBytes()).Count,
                BepInExInstalledByMod = loaderOwned,
                BepInExFiles = loaderOwned ? loaderFiles : [],
            };
            File.WriteAllText(Target(root, MarkerRelative),
                JsonSerializer.Serialize(marker, new JsonSerializerOptions { WriteIndented = true }));
            DeleteFile(Path.Combine(root, LegacyMarkerName));

            var message = new StringBuilder("La traducción se instaló correctamente.");
            if (migrated)
                message.Append("\n\nSe retiró la versión anterior del mod y el archivo original del juego quedó restaurado.");
            message.Append("\n\nLas actualizaciones del juego ya no borran la traducción. " +
                           "Los textos que aún no estén traducidos se mostrarán en inglés.");
            return new(true, message.ToString(), InstallState.Installed);
        }
        catch (UnauthorizedAccessException)
        {
            return NeedsAdmin();
        }
        catch (IOException ex) when (IsAccessDenied(ex))
        {
            return NeedsAdmin();
        }
        catch (Exception ex)
        {
            return new(false, $"La instalación no pudo completarse.\n\n{ex.Message}");
        }
    }

    private static List<string> ExtractBepInEx(string root)
    {
        var files = new List<string>();
        using var zip = new ZipArchive(new MemoryStream(ReadResource(BepInExResource)), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            if (!IsNeededBepInExFile(entry))
                continue;
            string relative = entry.FullName.Replace('/', '\\');
            string target = Target(root, relative);
            using var input = entry.Open();
            using var memory = new MemoryStream();
            input.CopyTo(memory);
            byte[] content = memory.ToArray();
            if (!File.Exists(target) || HashFile(target) != Hash(content))
                WriteFileAtomic(target, content);
            files.Add(relative);
        }
        Directory.CreateDirectory(Target(root, @"BepInEx\plugins"));
        return files;
    }

    private static bool IsNeededBepInExFile(ZipArchiveEntry entry) =>
        !string.IsNullOrEmpty(entry.Name) &&
        !ObsoleteRootFiles.Contains(entry.FullName, StringComparer.OrdinalIgnoreCase) &&
        !entry.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    public static OperationResult Uninstall(string root)
    {
        try
        {
            var validation = ValidateRoot(root);
            if (!validation.Success)
                return validation;
            root = Path.GetFullPath(root);
            if (IsGameRunning())
                return new(false, "Cierra Chill With You antes de desinstalar la traducción.");

            var marker = ReadMarker(root);
            if (marker is { Legacy: true })
            {
                RemoveLegacyPatch(root);
                return new(true, "Se retiró la versión anterior del mod y el archivo original del juego quedó restaurado.",
                    InstallState.Original);
            }

            DeleteDirectory(Target(root, PluginFolderRelative));
            DeleteFile(Target(root, PluginConfigRelative));

            var notes = new StringBuilder("La traducción se desinstaló.");
            if (marker?.BepInExInstalledByMod == true)
            {
                if (OtherPluginsPresent(root))
                {
                    notes.Append("\n\nBepInEx se dejó instalado porque hay otros mods que lo usan.");
                }
                else
                {
                    foreach (var relative in marker.BepInExFiles)
                        DeleteFile(Target(root, relative));
                    foreach (var generated in new[] { "BepInEx\\LogOutput.log", "BepInEx\\config\\BepInEx.cfg" })
                        DeleteFile(Target(root, generated));
                    foreach (var folder in new[] { "BepInEx\\cache", "BepInEx\\core", "BepInEx\\config", "BepInEx\\patchers", "BepInEx\\plugins", "BepInEx" })
                        DeleteDirectoryIfEmpty(Target(root, folder), recursiveForCache: folder == "BepInEx\\cache");
                }
            }
            else if (marker is not null)
            {
                notes.Append("\n\nBepInEx ya estaba instalado antes del mod, así que no se tocó.");
            }

            DeleteFile(Path.Combine(root, LegacyMarkerName));
            notes.Append("\n\nSi al abrir el juego aparece en portugués, cambia el idioma en Ajustes.");
            return new(true, notes.ToString(), InstallState.Original);
        }
        catch (UnauthorizedAccessException)
        {
            return NeedsAdmin();
        }
        catch (IOException ex) when (IsAccessDenied(ex))
        {
            return NeedsAdmin();
        }
        catch (Exception ex)
        {
            return new(false, $"No se pudo desinstalar la traducción.\n\n{ex.Message}");
        }
    }

    private static bool OtherPluginsPresent(string root)
    {
        string plugins = Target(root, @"BepInEx\plugins");
        if (!Directory.Exists(plugins))
            return false;
        return Directory.EnumerateFileSystemEntries(plugins).Any(entry =>
            !Path.GetFileName(entry).Equals("ChillWithYou_ESLatam", StringComparison.OrdinalIgnoreCase));
    }

    private static void RemoveLegacyPatch(string root)
    {
        var markerPath = Path.Combine(root, LegacyMarkerName);
        using (var document = JsonDocument.Parse(File.ReadAllText(markerPath)))
        {
            if (document.RootElement.TryGetProperty("files", out var files))
            {
                foreach (var entry in files.EnumerateArray())
                {
                    string relative = entry.GetProperty("RelativePath").GetString()!;
                    string originalHash = entry.GetProperty("OriginalHash").GetString()!;
                    string modifiedHash = entry.GetProperty("ModifiedHash").GetString()!;
                    string target = Target(root, relative);
                    string backup = target + LegacyBackupSuffix;
                    if (!File.Exists(target))
                        continue;

                    string current = HashFile(target);
                    if (current.Equals(modifiedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!File.Exists(backup) || !HashFile(backup).Equals(originalHash, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException(
                                $"No se encontró la copia original de {Path.GetFileName(target)}. " +
                                "Verifica los archivos del juego en Steam y vuelve a intentarlo.");
                        WriteFileAtomic(target, File.ReadAllBytes(backup));
                    }
                    DeleteFile(backup);
                }
            }
        }
        DeleteFile(markerPath);
    }

    private sealed class ModMarker
    {
        public string Mod { get; set; } = "";
        public string Version { get; set; } = "";
        public string Author { get; set; } = "";
        public string Mode { get; set; } = "";
        public DateTime InstalledUtc { get; set; }
        public int Translations { get; set; }
        public bool BepInExInstalledByMod { get; set; }
        public List<string> BepInExFiles { get; set; } = [];

        [System.Text.Json.Serialization.JsonIgnore]
        public bool Legacy => Mode != "bepinex-plugin";
    }

    private static ModMarker? ReadMarker(string root)
    {
        var path = Target(root, MarkerRelative);
        if (!File.Exists(path))
            path = Path.Combine(root, LegacyMarkerName);
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<ModMarker>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return new ModMarker { Version = "0" };
        }
    }

    public static OperationResult ExportManualZip(string destination)
    {
        try
        {
            destination = Path.GetFullPath(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (File.Exists(destination))
                File.Delete(destination);

            using var output = ZipFile.Open(destination, ZipArchiveMode.Create);
            using (var bepinex = new ZipArchive(new MemoryStream(ReadResource(BepInExResource)), ZipArchiveMode.Read))
            {
                foreach (var entry in bepinex.Entries.Where(IsNeededBepInExFile))
                {
                    var copy = output.CreateEntry($"{ManualFolder}/{entry.FullName}", CompressionLevel.Optimal);
                    copy.LastWriteTime = entry.LastWriteTime;
                    using var source = entry.Open();
                    using var target = copy.Open();
                    source.CopyTo(target);
                }
            }

            void Add(string path, byte[] content)
            {
                var entry = output.CreateEntry(path, CompressionLevel.Optimal);
                using var target = entry.Open();
                target.Write(content);
            }

            Add($"{ManualFolder}/BepInEx/plugins/ChillWithYou_ESLatam/{PluginFileName}", ReadResource(PluginResource));
            Add($"{ManualFolder}/BepInEx/plugins/ChillWithYou_ESLatam/{TranslationFileName}", TranslationBytes());
            Add("LEEME.txt",Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(ManualReadme)).ToArray());
            return new(true, $"Paquete manual creado: {destination}");
        }
        catch (Exception ex)
        {
            return new(false, $"No se pudo crear el paquete manual: {ex.Message}");
        }
    }

    private static string ManualReadme => $"""
        Chill With You — Español (Latinoamérica) {ModVersion}
        Traducción no oficial realizada por Susumi.

        INSTALAR
        1. Cierra el juego.
        2. En Steam: clic derecho en Chill With You > Administrar > Ver archivos locales.
        3. Abre la carpeta «{ManualFolder}» de este .zip y copia lo que hay dentro
           (la carpeta «BepInEx», «winhttp.dll» y «doorstop_config.ini») junto a «Chill With You.exe».
        4. Abre el juego. La primera vez se pondrá en español solo.
           Puedes cambiar de idioma cuando quieras en Ajustes.

        Tus partidas guardadas no se verán afectadas. Las actualizaciones de Steam no eliminan este parche.
        Si tenías una versión anterior que modificaba archivos del juego, usa antes «Verificar integridad de los archivos» en Steam.

        DESINSTALAR
        Borra de la carpeta del juego la carpeta «BepInEx», «winhttp.dll» y «doorstop_config.ini».
        Si usas otros mods con BepInEx, borra solo «BepInEx\plugins\ChillWithYou_ESLatam».
        Si después el juego aparece en portugués, cambia el idioma en Ajustes.

        Incluye BepInEx 5 (https://github.com/BepInEx/BepInEx, licencia LGPL-2.1).
        https://github.com/Lirienne16/ChillWithYou-ESLatam
        """;

    private static OperationResult NeedsAdmin() =>
        new(false, "Windows necesita permiso de administrador para escribir en la carpeta del juego.",
            NeedsElevation: true);

    private static bool IsAccessDenied(IOException ex) => (ex.HResult & 0xFFFF) == 5;

    private static string PluginPath(string root) => Target(root, Path.Combine(PluginFolderRelative, PluginFileName));
    private static string TranslationPath(string root) => Target(root, Path.Combine(PluginFolderRelative, TranslationFileName));

    private static void WriteFileAtomic(string target, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + $".tmp.{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static void DeleteFile(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static void DeleteDirectoryIfEmpty(string path, bool recursiveForCache = false)
    {
        if (!Directory.Exists(path))
            return;
        if (recursiveForCache)
            Directory.Delete(path, recursive: true);
        else if (!Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path);
    }

    private static string Target(string root, string relativePath)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La ruta de destino salió de la carpeta del juego.");
        return target;
    }

    public static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
