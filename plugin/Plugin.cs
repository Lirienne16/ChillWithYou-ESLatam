using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace ChillWithYouESLatam;

[BepInPlugin(Guid, Name, Version)]
[BepInProcess("Chill With You.exe")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string Guid = "susumi.chillwithyou.eslatam";
    public const string Name = "Chill With You — Español (Latinoamérica)";
    public const string Version = "1.0.0";

    internal const string TranslationFile = "es_latam.json";
    internal const string LanguageLabel = "Español (Latinoamérica)";
    internal const string CreditText = "Español (Latinoamérica) (MOD): Susumi";
    internal const string CreditObjectName = "SpanishLatamModCredit";

    private const int EnglishValue = 2;
    private const int PortugueseValue = 5;

    internal static ManualLogSource Log;
    internal static Dictionary<string, string> Translations = new(StringComparer.Ordinal);

    private static ConfigEntry<bool> _initialLanguageApplied;
    private static ConfigEntry<bool> _selectSpanishOnFirstRun;
    private static Type _languageType;
    private static FieldInfo _idField;
    private static FieldInfo _englishField;
    private static MethodInfo _languageSet;
    private static bool _applyingInitialLanguage;

    private static readonly Dictionary<string, string> StringReplacements = new(StringComparer.Ordinal)
    {
        ["Português"] = LanguageLabel,
        ["pt-BR"] = "es-MX",
    };

    private static readonly Dictionary<string, string> FieldRedirects = new(StringComparer.Ordinal)
    {
        ["Title_br"] = "Title_en",
        ["MainText_br"] = "MainText_en",
        ["_screenSpritePR"] = "_screenSpriteEN",
        ["_pomodoroTimerSpritePR"] = "_pomodoroTimerSpriteEN",
        ["_levelAndStorySpritePR"] = "_levelAndStorySpriteEN",
        ["_newEnvironmentSpritePR"] = "_newEnvironmentSpriteEN",
    };

    private static readonly string[] TypesWithPortugueseSpecifics =
    {
        "Bulbul.CurrentDateAndTimeUI",
        "Bulbul.LanguageSupplier",
        "Bulbul.SettingUI",
        "Bulbul.Mobile.SettingGeneralView",
        "Bulbul.News",
        "TutorialView",
    };

    private Harmony _harmony;

    private void Awake()
    {
        Log = Logger;
        _initialLanguageApplied = Config.Bind("General", "IdiomaInicialAplicado", false,
            "Se pone en true cuando el mod ya seleccionó el español la primera vez. " +
            "Después puedes cambiar de idioma en Ajustes cuando quieras.");
        _selectSpanishOnFirstRun = Config.Bind("General", "SeleccionarEspanolAlInicio", true,
            "Si es true, la primera vez que se abre el juego con el mod se elige el español.");

        if (!LoadTranslations())
            return;

        _harmony = new Harmony(Guid);
        int ok = 0, failed = 0;
        void Run(string description, Action patch)
        {
            try
            {
                patch();
                ok++;
            }
            catch (Exception ex)
            {
                failed++;
                Log.LogWarning($"No se pudo aplicar «{description}»; esa parte seguirá sin traducir. {ex.Message}");
            }
        }

        Run("textos traducidos", PatchLocalization);
        Run("idioma inicial", PatchInitialLanguage);
        Run("nombres, fechas, noticias y tutoriales", PatchPortugueseSpecifics);
        Run("botón de idioma en Ajustes", PatchLanguageButton);
        Run("créditos", PatchCredits);

        if (failed == 0)
            Log.LogInfo($"Traducción lista: {Translations.Count} textos, {ok} parches aplicados.");
        else
            Log.LogWarning($"Traducción cargada con avisos: {ok} parches aplicados y {failed} omitidos.");
    }

    private bool LoadTranslations()
    {
        string path = Path.Combine(Path.GetDirectoryName(Info.Location) ?? Paths.PluginPath, TranslationFile);
        try
        {
            Translations = FlatJson.Parse(File.ReadAllText(path));
            if (Translations.Count == 0)
                throw new InvalidDataException("el archivo está vacío");
            return true;
        }
        catch (Exception ex)
        {
            Log.LogError($"No se pudo leer {path}: {ex.Message}. El juego seguirá sin traducción.");
            return false;
        }
    }

    private static Type RequireType(string name) =>
        AccessTools.TypeByName(name) ?? throw new MissingMemberException($"No existe el tipo {name}.");

    private static MethodInfo RequireMethod(Type type, string name, Type[] parameters = null) =>
        AccessTools.Method(type, name, parameters)
        ?? throw new MissingMethodException($"No existe {type.FullName}.{name}.");

    private static FieldInfo RequireField(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException($"No existe {type.FullName}.{name}.");

    private static HarmonyMethod Hook(string name) =>
        new(AccessTools.Method(typeof(Plugin), name));

    private void PatchLocalization()
    {
        _languageType = RequireType("Bulbul.GameLanguageType");
        var dataType = RequireType("Bulbul.MasterData.LocalizationData");
        _idField = RequireField(dataType, "ID");
        _englishField = RequireField(dataType, "En");
        var wrapper = RequireType("Bulbul.LocalizationMasterWrapper");
        _harmony.Patch(RequireMethod(wrapper, "Get", new[] { dataType, _languageType }),
            prefix: Hook(nameof(LocalizationPrefix)));
    }

    private static bool LocalizationPrefix(object[] __args, ref string __result)
    {
        if (__args[0] == null || Convert.ToInt32(__args[1]) != PortugueseValue)
            return true;
        if (_idField.GetValue(__args[0]) is string id && Translations.TryGetValue(id, out var translated))
            __result = translated;
        else
            __result = _englishField.GetValue(__args[0]) as string;
        return false;
    }

    private void PatchInitialLanguage()
    {
        var supplier = RequireType("Bulbul.LanguageSupplier");
        _languageSet = RequireMethod(supplier, "Set", new[] { _languageType ?? RequireType("Bulbul.GameLanguageType") });
        _harmony.Patch(RequireMethod(supplier, "Get", Type.EmptyTypes), prefix: Hook(nameof(LanguageGetPrefix)));
    }

    private static void LanguageGetPrefix(object __instance)
    {
        if (_initialLanguageApplied.Value || _applyingInitialLanguage)
            return;
        if (!_selectSpanishOnFirstRun.Value)
        {
            _initialLanguageApplied.Value = true;
            return;
        }
        try
        {
            _applyingInitialLanguage = true;
            _languageSet.Invoke(__instance, new[] { Enum.ToObject(_languageSet.GetParameters()[0].ParameterType, PortugueseValue) });
            _initialLanguageApplied.Value = true;
            Log.LogInfo("Se seleccionó el español como idioma del juego.");
        }
        catch (Exception ex)
        {
            Log.LogDebug($"Aún no se puede cambiar el idioma: {(ex.InnerException ?? ex).Message}");
        }
        finally
        {
            _applyingInitialLanguage = false;
        }
    }

    private void PatchPortugueseSpecifics()
    {
        int patched = 0;
        foreach (var typeName in TypesWithPortugueseSpecifics)
        {
            var type = AccessTools.TypeByName(typeName);
            if (type == null)
            {
                Log.LogDebug($"No se encontró {typeName}.");
                continue;
            }
            foreach (var method in WithNested(type).SelectMany(DeclaredMethods))
            {
                try
                {
                    if (!PatchProcessor.GetOriginalInstructions(method).Any(NeedsReplacement))
                        continue;
                    _harmony.Patch(method, transpiler: Hook(nameof(ReplacePortugueseSpecifics)));
                    patched++;
                }
                catch (Exception ex)
                {
                    Log.LogDebug($"Se omitió {type.FullName}.{method.Name}: {ex.Message}");
                }
            }
        }
        if (patched == 0)
            throw new InvalidOperationException("no se encontró ningún texto ni recurso del portugués para reemplazar");
        Log.LogDebug($"Métodos ajustados para el español: {patched}.");
    }

    private static IEnumerable<Type> WithNested(Type type)
    {
        yield return type;
        foreach (var nested in type.GetNestedTypes(AccessTools.all))
            foreach (var inner in WithNested(nested))
                yield return inner;
    }

    private static IEnumerable<MethodBase> DeclaredMethods(Type type) =>
        type.GetMethods(AccessTools.all | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsAbstract && !method.ContainsGenericParameters && method.GetMethodBody() != null)
            .Cast<MethodBase>();

    private static bool NeedsReplacement(CodeInstruction instruction) =>
        (instruction.opcode == OpCodes.Ldstr && instruction.operand is string text && StringReplacements.ContainsKey(text)) ||
        (instruction.operand is FieldInfo field && FieldRedirects.ContainsKey(field.Name));

    private static IEnumerable<CodeInstruction> ReplacePortugueseSpecifics(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldstr && instruction.operand is string text &&
                StringReplacements.TryGetValue(text, out var replacement))
            {
                instruction.operand = replacement;
            }
            else if (instruction.operand is FieldInfo field && FieldRedirects.TryGetValue(field.Name, out var targetName))
            {
                var target = AccessTools.Field(field.DeclaringType, targetName);
                if (target != null)
                    instruction.operand = target;
            }
            yield return instruction;
        }
    }

    private void PatchLanguageButton()
    {
        var settingUi = RequireType("Bulbul.SettingUI");
        RequireField(settingUi, "_languagePTInteractableUI");
        RequireType("TMPro.TMP_Text");
        _harmony.Patch(RequireMethod(settingUi, "Setup", Type.EmptyTypes), postfix: Hook(nameof(SettingSetupPostfix)));
    }

    private static void SettingSetupPostfix(object __instance)
    {
        try
        {
            var button = AccessTools.Field(__instance.GetType(), "_languagePTInteractableUI").GetValue(__instance) as Component;
            var textType = AccessTools.TypeByName("TMPro.TMP_Text");
            var label = button != null ? button.GetComponentInChildren(textType, true) : null;
            if (label != null)
                AccessTools.Property(textType, "text").SetValue(label, LanguageLabel);
        }
        catch (Exception ex)
        {
            Log.LogWarning($"No se pudo renombrar el botón de idioma: {ex.Message}");
        }
    }

    private void PatchCredits()
    {
        var settingUi = RequireType("Bulbul.SettingUI");
        RequireField(settingUi, "_creditScrollRect");
        RequireType("TMPro.TextMeshProUGUI");
        _harmony.Patch(RequireMethod(settingUi, "OnOpenCreditTab", Type.EmptyTypes), postfix: Hook(nameof(CreditPostfix)));
    }

    private static void CreditPostfix(object __instance)
    {
        try
        {
            var scrollRect = AccessTools.Field(__instance.GetType(), "_creditScrollRect").GetValue(__instance);
            var content = scrollRect == null ? null : AccessTools.Property(scrollRect.GetType(), "content").GetValue(scrollRect) as Transform;
            if (content == null || content.Find(CreditObjectName) != null)
                return;
            var textType = AccessTools.TypeByName("TMPro.TextMeshProUGUI");
            var texts = content.GetComponentsInChildren(textType, true);
            if (texts.Length == 0)
                return;
            var clone = UnityEngine.Object.Instantiate(texts[texts.Length - 1].gameObject, content, false);
            clone.name = CreditObjectName;
            AccessTools.Property(textType, "text").SetValue(clone.GetComponent(textType), CreditText);
            clone.transform.SetAsLastSibling();
        }
        catch (Exception ex)
        {
            Log.LogWarning($"No se pudo agregar el crédito: {ex.Message}");
        }
    }
}
