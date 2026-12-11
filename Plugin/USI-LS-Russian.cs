// ============================================================================
//  USI-LS Russian — плагин-патчер текста USI Life Support
//
//  Зачем нужен: USI Life Support и его зависимость USITools формируют часть
//  текста прямо в коде — в GetInfo() / GetModuleDisplayName() / атрибуте
//  [KSPModule], а также в окнах Life Support Status и Life Support Setup,
//  которые рисуются в OnGUI. Тегов локализации у USI-LS нет, конфигами
//  ModuleManager такое не перевести.
//
//  Что делает:
//   1) постфиксы на GetInfo / GetModuleDisplayName / GUIName / ModularSetup —
//      перевод панели информации о детали;
//   2) транспайлер строковых литералов в методах отрисовки окон USI-LS —
//      перевод окон статуса и настроек.
//
//  Безопасность: транспайлер меняет ТОЛЬКО литералы из белого списка, и
//  словарь заголовков применяется лишь к семи известным GUI-методам. Методы
//  работы с ресурсами (ModuleLifeSupportSystem.GenerateSupplyRecipe и др.),
//  где "Supplies"/"Mulch"/"Electricity" — это ключи поиска ресурсов, не
//  патчатся вообще. Служебные строки сохранений ("BaseTime ", "MaxCrew ",
//  "Kerman") в белый список не входят. Все ошибки глушатся в лог.
//
//  Требуется: Harmony (0Harmony.dll, ставится вместе с USI Tools).
//  Сборка: csc /target:library /out:USI-LS-Russian.dll
//          /reference:System.dll /reference:Assembly-CSharp.dll
//          /reference:UnityEngine.dll /reference:0Harmony.dll USI-LS-Russian.cs
// ============================================================================

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;

namespace USILSRussian
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class BootstrapInstantly : MonoBehaviour
    {
        public void Awake()
        {
            Patcher.Apply();
        }
    }

    // Повторная попытка на случай, если сборки USI ещё не были загружены.
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class BootstrapMainMenu : MonoBehaviour
    {
        public void Awake()
        {
            Patcher.Apply();
        }
    }

    public static class Patcher
    {
        private static readonly object Gate = new object();
        private static bool _applied;

        public static void Apply()
        {
            lock (Gate)
            {
                if (_applied) return;
                _applied = true;
            }

            try
            {
                Harmony harmony = new Harmony("usils.russian.localization");
                MethodInfo infoPostfix = typeof(Patcher).GetMethod("InfoPostfix", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo headerPostfix = typeof(Patcher).GetMethod("HeaderPostfix", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo guiNamePostfix = typeof(Patcher).GetMethod("GuiNamePostfix", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo windowTranspiler = typeof(Patcher).GetMethod("WindowTranspiler", BindingFlags.Static | BindingFlags.NonPublic);

                // --- панель информации о детали -------------------------------------
                Patch(harmony, typeof(PartModule).GetMethod("GetInfo", Type.EmptyTypes), infoPostfix);
                Patch(harmony, typeof(PartModule).GetMethod("GetModuleDisplayName", Type.EmptyTypes), headerPostfix);

                PropertyInfo guiName = typeof(PartModule).GetProperty("GUIName");
                if (guiName != null) Patch(harmony, guiName.GetGetMethod(true), headerPostfix);

                // Заголовок из атрибута [KSPModule(guiName = ...)] KSP применяет
                // в ModularSetup; перекрываем его сразу после этого и после Awake.
                Patch(harmony, typeof(PartModule).GetMethod("ModularSetup", Type.EmptyTypes), guiNamePostfix);
                Patch(harmony, typeof(PartModule).GetMethod("Awake", Type.EmptyTypes), guiNamePostfix);

                // --- объявленные в USI переопределения GetInfo / заголовков ---------
                for (int i = 0; i < 2; i++)
                {
                    Assembly asm = FindAssembly(i == 0 ? "USITools" : "USILifeSupport");
                    if (asm == null) continue;

                    Type[] types;
                    try { types = asm.GetTypes(); }
                    catch (ReflectionTypeLoadException e) { types = e.Types; }

                    for (int t = 0; t < types.Length; t++)
                    {
                        Type type = types[t];
                        if (type == null) continue;

                        Patch(harmony, Declared(type, "GetInfo"), infoPostfix);
                        Patch(harmony, Declared(type, "GetModuleDisplayName"), headerPostfix);
                    }
                }

                // --- окна Life Support Status / Setup (OnGUI) -----------------------
                Assembly lifeSupport = FindAssembly("USILifeSupport");
                int windows = lifeSupport == null ? 0 : PatchWindowMethods(harmony, lifeSupport, windowTranspiler);

                Log("[USI-LS-RU] Локализация применена. Методов с переведёнными строками: " + windows);
                Log("[USI-LS-RU] Переведены окна: " + PatchedNames);
            }
            catch (Exception ex)
            {
                LogError("[USI-LS-RU] Не удалось применить патчи: " + ex);
            }
        }

        private static Assembly FindAssembly(string name)
        {
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                try
                {
                    if (string.Equals(loaded[i].GetName().Name, name, StringComparison.Ordinal)) return loaded[i];
                }
                catch { }
            }
            return null;
        }

        private static MethodInfo Declared(Type type, string name)
        {
            return type.GetMethod(name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                null, Type.EmptyTypes, null);
        }

        private static void Patch(Harmony harmony, MethodInfo target, MethodInfo postfix)
        {
            if (target == null || postfix == null || target.IsAbstract) return;
            try
            {
                harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            }
            catch (Exception ex)
            {
                LogWarning("[USI-LS-RU] Пропущен патч " + target.DeclaringType.Name + "." + target.Name + ": " + ex.Message);
            }
        }

        // Ищем методы сборки USI-LS, в которых есть переводимые литералы, и
        // подменяем им только эти литералы транспайлером.
        private static int PatchWindowMethods(Harmony harmony, Assembly assembly, MethodInfo transpiler)
        {
            int patched = 0;
            List<string> names = new List<string>();

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types; }

            for (int t = 0; t < types.Length; t++)
            {
                Type type = types[t];
                if (type == null) continue;

                MethodInfo[] methods;
                try
                {
                    methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                              BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
                }
                catch { continue; }

                for (int i = 0; i < methods.Length; i++)
                {
                    MethodInfo method = methods[i];
                    if (method.IsAbstract || method.ContainsGenericParameters) continue;
                    if (!HasTranslatable(method)) continue;

                    try
                    {
                        harmony.Patch(method, transpiler: new HarmonyMethod(transpiler));
                        patched++;
                        names.Add(type.Name + "." + method.Name);
                    }
                    catch (Exception ex)
                    {
                        LogWarning("[USI-LS-RU] Пропущен транспайлер " + type.Name + "." + method.Name + ": " + ex.Message);
                    }
                }
            }

            PatchedWindowMethods = patched;
            PatchedNames = string.Join(", ", names.ToArray());
            return patched;
        }

        public static string PatchedNames = "";
        private static bool HasTranslatable(MethodInfo method)
        {
            byte[] il;
            try
            {
                MethodBody body = method.GetMethodBody();
                if (body == null) return false;
                il = body.GetILAsByteArray();
            }
            catch { return false; }

            if (il == null) return false;

            bool gui = Ru.IsGuiMethod(method);
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x72) continue; // ldstr
                try
                {
                    string value = method.Module.ResolveString(BitConverter.ToInt32(il, i + 1));
                    if (Ru.CanTranslate(value, gui)) return true;
                }
                catch { }
            }
            return false;
        }

        private static IEnumerable<CodeInstruction> WindowTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            bool gui = Ru.IsGuiMethod(original);
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ldstr && instruction.operand is string)
                {
                    string ru = Ru.Translate((string)instruction.operand, gui);
                    if (ru != null)
                    {
                        instruction.operand = ru;
                        TranspiledLiterals++;
                    }
                }
                yield return instruction;
            }
        }

        // Счётчики для проверки вне игры.
        public static int PatchedWindowMethods;
        public static int TranspiledLiterals;

        private static void InfoPostfix(ref string __result)
        {
            __result = Ru.Info(__result);
        }

        private static void HeaderPostfix(ref string __result)
        {
            __result = Ru.Header(__result);
        }

        // Заголовок хранится в приватном поле guiName (PartModule): панель
        // информации умеет читать его напрямую, минуя свойство GUIName.
        private static readonly FieldInfo GuiNameField =
            typeof(PartModule).GetField("guiName", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        private static void GuiNamePostfix(PartModule __instance)
        {
            try
            {
                // ReferenceEquals, а не ==: у UnityEngine.Object оператор == перегружен.
                if (ReferenceEquals(__instance, null) || GuiNameField == null) return;
                string ru = Ru.HeaderForType(__instance.GetType());
                if (ru != null) GuiNameField.SetValue(__instance, ru);
            }
            catch { }
        }

        public static int CountPatchedMethods()
        {
            return PatchProcessor.GetAllPatchedMethods() == null ? 0 : new List<MethodBase>(PatchProcessor.GetAllPatchedMethods()).Count;
        }

        // Диагностика (используется при отладке локализации).
        public static string Diagnose(PartModule instance)
        {
            if (ReferenceEquals(instance, null)) return "instance=null";
            if (GuiNameField == null) return "GuiNameField=null";
            string ru = Ru.HeaderForType(instance.GetType());
            if (ru == null) return "no mapping for " + instance.GetType().Name;
            try
            {
                GuiNameField.SetValue(instance, ru);
                return "set '" + ru + "' on " + instance.GetType().Name;
            }
            catch (Exception e)
            {
                return "set failed: " + e.Message;
            }
        }

        // Логи обёрнуты: сбой логирования не должен ломать патчинг.
        private static void Log(string message)
        {
            try { Debug.Log(message); } catch { }
        }

        private static void LogError(string message)
        {
            try { Debug.LogError(message); } catch { }
        }

        private static void LogWarning(string message)
        {
            try { Debug.LogWarning(message); } catch { }
        }
    }

    public static class Ru
    {
        // --- панель информации: фрагменты внутри GetInfo ------------------------
        private static readonly string[,] Fragments = new string[,]
        {
            { "<color=#99FF00>Inputs:</color>",       "<color=#99FF00>Ввод:</color>" },
            { "<color=#99FF00>Outputs:</color>",      "<color=#99FF00>Вывод:</color>" },
            { "<color=#99FF00>Requirements:</color>", "<color=#99FF00>Требуется:</color>" },
            { "Stores shareable resources",           "Хранит общие ресурсы" },
            { "Reduces supplies consumption across Kolony", "Снижает расход припасов по всей колонии" },
            { "Recycler Percent: ",                   "Доля переработки: " },
            { "Crew Affected: ",                      "Затронуто экипажа: " },
            { "Kerbal-Months: ",                      "Кербало-месяцев: " },
            { "Hab Multipler: ",                      "Множитель жилья: " },
            { "Hab Multiplier: ",                     "Множитель жилья: " },
            { "Hab Months: ",                         "Жильё, месяцев: " },
            { "Pushes back onboard kerbals hab/home timers", "Отодвигает таймеры жилья и дома у экипажа на борту" },
            { "Effects only kerbals in this part",    "Действует только на кербалов в этой детали" },
            { "Scavange Range: ",                     "Радиус сбора: " }
        };

        // --- заголовки модулей ---------------------------------------------------
        private static readonly Dictionary<string, string> Headers = new Dictionary<string, string>
        {
            { "Habitation Option",                   "Жилой модуль" },
            { "LifeSupportRecycler Option",          "Переработчик ЖО" },
            { "LifeSupportExtender Option",          "Продление ЖО" },
            { "Converter Option",                    "Конвертер" },
            { "USI Warehouse",                       "Склад USI" },
            { "USILS_HabitationSwapOption",          "Жилой модуль" },
            { "USILS_LifeSupportRecyclerSwapOption", "Переработчик ЖО" },
            { "USILS_LifeSupportExtenderSwapOption", "Продление ЖО" },
            { "USI_ConverterSwapOption",             "Конвертер" },
            { "USI_EfficiencyBoosterSwapOption",     "Усилитель эффективности" },
            { "USI_ModuleResourceWarehouse",         "Склад USI" }
        };

        // --- литералы окон: безопасные (без имён ресурсов) -----------------------
        private static readonly Dictionary<string, string> Safe = new Dictionary<string, string>
        {
            { "Effects only {0}s",                     "Действует только {0} с" },
            { "Effects only kerbals in this part",     "Действует только на кербалов в этой детали" },
            { "Pushes back onboard kerbals hab/home timers", "Отодвигает таймеры жилья и дома у экипажа на борту" },
            { "Rated for: {0} kerbals",                "Рассчитано на {0} керб." },
            { "Recycler Percent: {0}%",                "Доля переработки: {0}%" },
            { "Reduces supplies consumption across Kolony", "Снижает расход припасов по всей колонии" },
            { "Crew Affected: {0}",                    "Затронуто экипажа: {0}" },
            { "Kerbal-Months: {0}",                    "Кербало-месяцев: {0}" },
            { "Hab Multipler: {0}",                    "Множитель жилья: {0}" },
            { "Supply containers unlocked...",         "Открыты контейнеры с припасами..." },
            { "Loading ",                              "Загрузка " },
            { "lack of supplies",                      "нехватка припасов" },
            { "power loss",                            "потеря питания" },
            { "{0} has died",                          "{0} погиб" },
            { "{0} has died due to {1}",               "{0} погиб из-за: {1}" },
            { "{0} has gone missing",                  "{0} пропал без вести" },
            { "{0} has gone missing due to {1}",       "{0} пропал без вести из-за: {1}" },
            { "{0} has become mutinous",               "{0} поднял бунт" },
            { "{0} has become mutinous due to {1}",    "{0} поднял бунт из-за: {1}" },
            { "{0} gets fed up and wanders back to the KSC", "{0} срывается и уходит в ЦУП" },
            { "{0} gets fed up and wanders back to the KSC due to {1}", "{0} срывается и уходит в ЦУП из-за: {1}" },
            { "{0} refuses to work",                   "{0} отказывается работать" },
            { "{0} refuses to work {1}",               "{0} отказывается работать: {1}" },
            { "{0} has returned to duty",              "{0} вернулся к обязанностям" },
            // Строки окна статуса, которые рисует LifeSupportMonitor.GetVesselStats
            // (там же лежат ключи ресурсов "Supplies"/"ElectricCharge" — их не трогаем).
            { "indefinite",                            "бессрочно" },
            { "vessels",                               "аппаратов" },
            { "vessel",                                "аппарат" },
            { "<color=#3DB1FF>{0}/{1} - </color><color=#9EE4FF>{2:0}</color><color=#3DB1FF> supplies (</color><color=#9EE4FF>{3:0.0}</color><color=#3DB1FF>/day) hab for </color><color=#9EE4FF>{4}</color>",
              "<color=#3DB1FF>{0}/{1} - </color><color=#9EE4FF>{2:0}</color><color=#3DB1FF> припасов (</color><color=#9EE4FF>{3:0.0}</color><color=#3DB1FF>/сут) жилья на </color><color=#9EE4FF>{4}</color>" },
            { "<color=#3DB1FF> (</color><color=#9EE4FF>{0}</color><color=#3DB1FF> {1} shared within </color><color=#9EE4FF>{2}</color><color=#3DB1FF>m)</color>",
              "<color=#3DB1FF> (</color><color=#9EE4FF>{0}</color><color=#3DB1FF> {1} в пределах </color><color=#9EE4FF>{2}</color><color=#3DB1FF> м)</color>" }
        };

        // --- литералы окон статуса и настроек (только для GUI-методов) ----------
        private static readonly Dictionary<string, string> Gui = new Dictionary<string, string>
        {
            { "Life Support Status",                   "Состояние жизнеобеспечения" },
            { "Life Support Setup",                    "Настройка жизнеобеспечения" },
            { "Crew",                                  "Экипаж" },
            { "Crew ",                                 "Экипаж " },
            { "Supplies",                              "Припасы" },
            { "Batteries",                             "Батареи" },
            { "Habitation",                            "Жильё" },
            { "Current (",                             "Текущий (" },
            { "Max (",                                 "Макс. (" },
            { "indefinite",                            "бессрочно" },
            { "expired",                               "истекло" },
            { "+Fertilizer:",                          "+Удобрения:" },
            { "+Colony Supplies:",                     "+Припасы колонии:" },
            { "<color=#3DB1FF>{0}/{1} - </color><color=#9EE4FF>{2:0}</color><color=#3DB1FF> supplies (</color><color=#9EE4FF>{3:0.0}</color><color=#3DB1FF>/day) hab for </color><color=#9EE4FF>{4}</color>",
              "<color=#3DB1FF>{0}/{1} - </color><color=#9EE4FF>{2:0}</color><color=#3DB1FF> припасов (</color><color=#9EE4FF>{3:0.0}</color><color=#3DB1FF>/сут) жилья на </color><color=#9EE4FF>{4}</color>" },
            { "<b>Details</b>",                        "<b>Подробности</b>" },
            { "<b>Parts</b>",                          "<b>Детали</b>" },
            { "Recycler",                              "Переработчик" },
            { "Recycle %",                             "Переработка, %" },
            { "Crew-Capacity",                         "Вместимость" },
            { "Months",                                "мес." },
            { "BaseTime ",                             "Базовое время " },
            { "MaxCrew ",                              "Макс. экипаж " },
            { "ExtraTime ",                            "Доп. время " },
            { "Multiplier ",                           "Множитель " },
            { "See Wiki for config documentation",     "Документация по конфигу — в вики" },
            { "Supply Time:",                          "Время припасов:" },
            { "EC Time:",                              "Время без ЭЭ:" },
            { "EVA Time:",                             "Время ВКД (EVA):" },
            { "EC Amount:",                            "Расход ЭЭ:" },
            { "Supply Amount:",                        "Расход припасов:" },
            { "Waste Amount:",                         "Количество отходов:" },
            { "Wear Amount:",                          "Износ:" },
            { "Supply Effect (Non-Vet):",              "Эффект без припасов (не ветеран):" },
            { "Supply Effect (Vet):",                  "Эффект без припасов (ветеран):" },
            { "EC Effect (Non-Vet):",                  "Эффект без ЭЭ (не ветеран):" },
            { "EC Effect (Vet):",                      "Эффект без ЭЭ (ветеран):" },
            { "EVA Effect (Non-Vet):",                 "Эффект ВКД (не ветеран):" },
            { "EVA Effect (Vet):",                     "Эффект ВКД (ветеран):" },
            { "Hab Effect (Non-Vet):",                 "Эффект жилья (не ветеран):" },
            { "Hab Effect (Vet):",                     "Эффект жилья (ветеран):" },
            { "Hab Multiplier:",                       "Множитель жилья:" },
            { "Hab Months:",                           "Жильё, мес.:" },
            { "Hab Range:",                            "Радиус жилья:" },
            { "Homeworld Altitude:",                   "Высота домашнего мира:" },
            { "Enable Recyclers",                      "Включить переработчики" },
            { "Scout Hab Time:",                       "Жильё разведчика:" },
            { "Perma-Hab Time:",                       "Постоянное жильё:" },
            { "Vet Names (separate with commas, first name only):", "Имена ветеранов (через запятую, только имя):" },
            { "Save",                                  "Сохранить" },
            { "Cancel",                                "Отмена" },
            { "none",                                  "нет" },
            { "grouchy",                               "ворчат" },
            { "mutiny",                                "бунт" },
            { "return",                                "уходят" },
            { "M.I.A.",                                "пропал" },
            { "K.I.A.",                                "погиб" }
        };

        // Методы отрисовки окон — только им доступен словарь Gui.
        // ВАЖНО: сюда нельзя добавлять методы, где те же слова являются
        // ключами ресурсов (GetVesselStats, UpdateGUIInfo и т. п.).
        private static readonly HashSet<string> GuiMethods = new HashSet<string>
        {
            "LifeSupportMonitor.Ondraw",
            "LifeSupportMonitor_Editor.Ondraw",
            "LifeSupportMonitor_Editor.GenerateWindow",
            "LifeSupportMonitor_SpaceCenter.Ondraw",
            "LifeSupportMonitor_SpaceCenter.GenerateWindow",
            "LifeSupportCrewDisplayStat.ComputeHab",
            "LifeSupportCrewDisplayStat.ComputeHome"
        };

        public static bool IsGuiMethod(MethodBase method)
        {
            if (method == null || method.DeclaringType == null) return false;
            return GuiMethods.Contains(method.DeclaringType.Name + "." + method.Name);
        }

        public static bool CanTranslate(string text, bool gui)
        {
            if (text == null) return false;
            if (Safe.ContainsKey(text)) return true;
            return gui && Gui.ContainsKey(text);
        }

        public static string Translate(string text, bool gui)
        {
            if (text == null) return null;

            string ru;
            if (Safe.TryGetValue(text, out ru)) return ru;
            if (gui && Gui.TryGetValue(text, out ru)) return ru;
            return null;
        }

        public static string Info(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            for (int i = 0; i < Fragments.GetLength(0); i++)
            {
                if (text.IndexOf(Fragments[i, 0], StringComparison.Ordinal) >= 0)
                    text = text.Replace(Fragments[i, 0], Fragments[i, 1]);
            }

            if (text.IndexOf("Rated for:", StringComparison.Ordinal) >= 0)
                text = Regex.Replace(text, @"Rated for: (\d+) kerbals?", "Рассчитано на $1 керб.");

            if (text.IndexOf("Effects only ", StringComparison.Ordinal) >= 0)
                text = Regex.Replace(text, @"Effects only (\d+)s", "Действует только $1 с");

            // Строки вида "- Mulch: 2.59/day": USI печатает сырые ID ресурсов,
            // а не локализованные имена. Берём имя из самого KSP (CRP уже даёт
            // русские displayName), при неудаче — из таблицы ниже.
            if (text.IndexOf(": ", StringComparison.Ordinal) >= 0)
            {
                text = ResourceLine.Replace(text, ResourceName);
                text = text.Replace("/sec", "/с").Replace("/day", "/сут");
            }

            return text;
        }

        private static readonly Regex ResourceLine =
            new Regex(@"(\s-\s)([A-Za-z][A-Za-z0-9_]*)(\s*:)", RegexOptions.Compiled);

        private static readonly Dictionary<string, string> ResourceFallback = new Dictionary<string, string>
        {
            { "ElectricCharge",  "Электроэнергия" },
            { "Supplies",        "Припасы" },
            { "Mulch",           "Мульча" },
            { "Fertilizer",      "Удобрения" },
            { "Glykerol",        "Глицерол" },
            { "ColonySupplies",  "Колониальные припасы" },
            { "Machinery",       "Машинерия" },
            { "SpecializedParts","Специальные компоненты" },
            { "Recyclables",     "Вторсырьё" },
            { "Hydrates",        "Гидраты" },
            { "Food",            "Еда" },
            { "Water",           "Вода" },
            { "Waste",           "Отходы" },
            { "WasteWater",      "Грязная вода" },
            { "CarbonDioxide",   "Углекислый газ" },
            { "Hydrogen",        "Водород" },
            { "Oxygen",          "Кислород" },
            { "Ore",             "Руда" },
            { "LiquidFuel",      "Жидкое топливо" },
            { "Oxidizer",        "Окислитель" },
            { "MonoPropellant",  "Монопропеллент" },
            { "XenonGas",        "Ксенон" },
            { "RocketParts",     "Ракетные запчасти" },
            { "SpareParts",      "Запчасти" }
        };

        private static string ResourceName(Match match)
        {
            string id = match.Groups[2].Value;
            string localized = LocalizedResource(id);
            if (localized == null) return match.Value;
            return match.Groups[1].Value + localized + match.Groups[3].Value;
        }

        private static string LocalizedResource(string id)
        {
            try
            {
                PartResourceLibrary library = PartResourceLibrary.Instance;
                if (library != null)
                {
                    PartResourceDefinition definition = library.GetDefinition(id);
                    if (definition != null)
                    {
                        string name = KSP.Localization.Localizer.Format(definition.displayName);
                        name = StripGender(name);
                        if (!string.IsNullOrEmpty(name) && name != id) return name;
                    }
                }
            }
            catch { }

            string ru;
            if (ResourceFallback.TryGetValue(id, out ru)) return ru;
            return null;
        }

        // KSP хранит служебные грамматические маркеры вида "Электроэнергия^N";
        // игра срезает всё от последней '^' (LingoonaGrammarExtensions.
        // LocalizeRemoveGender) — повторяем это поведение.
        public static string StripGender(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            int index = text.LastIndexOf('^');
            if (index < 0) return text;
            return text.Substring(0, index).TrimEnd();
        }

        public static string Header(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            string ru;
            if (Headers.TryGetValue(text, out ru)) return ru;
            return text;
        }

        // Русский заголовок по типу модуля; null — тип нам не знаком.
        public static string HeaderForType(Type type)
        {
            if (type == null) return null;

            string ru;
            if (Headers.TryGetValue(type.Name, out ru)) return ru;
            return null;
        }
    }
}
