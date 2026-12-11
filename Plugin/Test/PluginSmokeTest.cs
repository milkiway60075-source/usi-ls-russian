using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;

class Program
{
    static string Managed = @"D:\SteamLibrary\steamapps\common\Kerbal Space Program\KSP_x64_Data\Managed";
    static string GameData = @"D:\SteamLibrary\steamapps\common\Kerbal Space Program\GameData";

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string name = new AssemblyName(e.Name).Name;
        string[] dirs = new string[]
        {
            Managed,
            Path.Combine(GameData, "000_USITools"),
            Path.Combine(GameData, "000_Harmony")
        };
        foreach (string dir in dirs)
        {
            string path = Path.Combine(dir, name + ".dll");
            if (File.Exists(path)) return Assembly.LoadFrom(path);
        }
        return null;
    }

    static List<string> Literals(MethodBase method)
    {
        List<string> result = new List<string>();
        List<CodeInstruction> current = null;
        try { current = PatchProcessor.GetCurrentInstructions(method, 0, null); }
        catch { current = null; }

        if (current != null)
        {
            foreach (CodeInstruction ci in current)
            {
                if (ci.opcode == System.Reflection.Emit.OpCodes.Ldstr && ci.operand is string) result.Add((string)ci.operand);
            }
            return result;
        }

        foreach (KeyValuePair<System.Reflection.Emit.OpCode, object> pair in PatchProcessor.ReadMethodBody(method))
        {
            if (pair.Key == System.Reflection.Emit.OpCodes.Ldstr && pair.Value is string) result.Add((string)pair.Value);
        }
        return result;
    }

    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;

        Assembly ac = Assembly.LoadFrom(Path.Combine(Managed, "Assembly-CSharp.dll"));
        Assembly ut = Assembly.LoadFrom(Path.Combine(GameData, @"000_USITools\USITools.dll"));
        Assembly usi = Assembly.LoadFrom(Path.Combine(GameData, @"UmbraSpaceIndustries\LifeSupport\USILifeSupport.dll"));
        Assembly plugin = Assembly.LoadFrom(args[0]);

        Type patcher = plugin.GetType("USILSRussian.Patcher");
        patcher.GetMethod("Apply").Invoke(null, null);
        Console.WriteLine("Patcher.Apply(): ok");
        Console.WriteLine("Патчей на методы окон: " + patcher.GetField("PatchedWindowMethods").GetValue(null));
        Console.WriteLine("Заменено литералов транспайлером: " + patcher.GetField("TranspiledLiterals").GetValue(null));
        Console.WriteLine();

        Type pm = ac.GetType("PartModule");
        FieldInfo guiField = pm.GetField("guiName", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        Type warehouse = ut.GetType("USITools.USI_ModuleResourceWarehouse");
        object w = FormatterServices.GetUninitializedObject(warehouse);
        guiField.SetValue(w, "USI Warehouse");
        Console.WriteLine("Склад: Diagnose = " + patcher.GetMethod("Diagnose").Invoke(null, new object[] { w }));
        Console.WriteLine("Склад: GUIName  = '" + pm.GetProperty("GUIName").GetGetMethod(true).Invoke(w, null) + "'");
        Console.WriteLine("Склад: GetInfo  = '" + warehouse.GetMethod("GetInfo").Invoke(w, null) + "'");
        Console.WriteLine();

        Type monitor = null, editor = null;
        foreach (Type t in usi.GetTypes())
        {
            if (t.Name == "LifeSupportMonitor") monitor = t;
            if (t.Name == "LifeSupportMonitor_Editor") editor = t;
        }

        MethodBase generate = editor.GetMethod("GenerateWindow", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        MethodBase setup = usi.GetTypes().Length > 0
            ? FindMethod(usi, "LifeSupportMonitor_SpaceCenter", "GenerateWindow")
            : null;

        Console.WriteLine("--- окно статуса: литералы после патча ---");
        List<string> gl = Literals(generate);
        Print(gl);

        Console.WriteLine("--- окно настроек: литералы после патча ---");
        Print(Literals(setup));

        Console.WriteLine("--- БЕЗОПАСНОСТЬ: ключи ресурсов не тронуты ---");
        Check(Literals(FindMethod(usi, "ModuleLifeSupportSystem", "GenerateSupplyRecipe")), "Supplies", "Mulch");
        Check(Literals(FindMethod(usi, "LifeSupportMonitor", "GetVesselStats")), "Supplies");
        Check(Literals(FindMethod(usi, "LifeSupportMonitor_Editor", "UpdateGUIInfo")), "Supplies", "Fertilizer");

        Console.WriteLine();
        Console.WriteLine("Методов под патчами: " + new List<MethodBase>(PatchProcessor.GetAllPatchedMethods()).Count);

        // Прямая проверка логики транспайлера на настоящем MethodBase.
        Console.WriteLine();
        Console.WriteLine("--- прямая проверка транспайлера ---");
        MethodInfo transpiler = patcher.GetMethod("WindowTranspiler", BindingFlags.NonPublic | BindingFlags.Static);
        foreach (string probe in new string[] { "Life Support Status", "Supplies", "Crew", "indefinite", "Cancel", "BaseTime ", "{0} has died", "Kerman", "BaseTime" })
        {
            List<CodeInstruction> input = new List<CodeInstruction>();
            input.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ldstr, probe));
            input.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ret));
            object[] targs = new object[] { input, generate };
            IEnumerable<CodeInstruction> output = (IEnumerable<CodeInstruction>)transpiler.Invoke(null, targs);
            string got = null;
            foreach (CodeInstruction ci in output) { if (ci.opcode == System.Reflection.Emit.OpCodes.Ldstr) got = (string)ci.operand; }
            Console.WriteLine("   '" + probe + "' -> '" + got + "'");
        }

        Console.WriteLine("   --- окно настроек (LifeSupportMonitor_SpaceCenter.GenerateWindow) ---");
        foreach (string probe in new string[] { "Life Support Setup", "Supply Time:", "EC Time:", "EVA Time:", "EC Amount:", "EC Effect (Non-Vet):", "EC Effect (Vet):", "Wear Amount:", "Save", "Cancel", "Enable Recyclers", "M.I.A.", "K.I.A.", "none", "grouchy", "mutiny", "return", "Hab Multiplier:", "Vet Names (separate with commas, first name only):" })
        {
            List<CodeInstruction> input = new List<CodeInstruction>();
            input.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ldstr, probe));
            input.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ret));
            IEnumerable<CodeInstruction> output = (IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[] { input, setup });
            string got = null;
            foreach (CodeInstruction ci in output) { if (ci.opcode == System.Reflection.Emit.OpCodes.Ldstr) got = (string)ci.operand; }
            Console.WriteLine("   '" + probe + "' -> '" + got + "'");
        }

        Console.WriteLine();
        Console.WriteLine("--- Ru.Info: имена ресурсов и единицы ---");
        Type ru = plugin.GetType("USILSRussian.Ru");
        MethodInfo info = ru.GetMethod("Info");
        string sample = "<color=#99FF00>Inputs:</color>\n - Mulch: 2.59/day\n - Fertilizer: 0.26/day\n - ElectricCharge: 0.26/sec\n" +
                        "<color=#99FF00>Outputs:</color>\n - Supplies: 2.85/day\n" +
                        "Reduces supplies consumption across Kolony\nRecycler Percent: 60%\nCrew Affected: 1\n" +
                        "Kerbal-Months: 0\nHab Multipler: 0.70\nRated for: 4 kerbals\nEffects only 21600s";
        Console.WriteLine(info.Invoke(null, new object[] { sample }));

        Console.WriteLine("--- строка колониальных припасов (окно редактора) ---");
        List<CodeInstruction> colony = new List<CodeInstruction>();
        colony.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ldstr,
            "<color=#3DB1FF>{0}/{1} - </color><color=#9EE4FF>{2:0}</color><color=#3DB1FF> supplies (</color><color=#9EE4FF>{3:0.0}</color><color=#3DB1FF>/day) hab for </color><color=#9EE4FF>{4}</color>"));
        colony.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ret));
        IEnumerable<CodeInstruction> colonyOut = (IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[] { colony, generate });
        foreach (CodeInstruction ci in colonyOut) { if (ci.opcode == System.Reflection.Emit.OpCodes.Ldstr) Console.WriteLine("   " + ci.operand); }

        Console.WriteLine("--- окно в полёте (LifeSupportMonitor.GetVesselStats) ---");
        MethodBase vesselStats = FindMethod(usi, "LifeSupportMonitor", "GetVesselStats");
        foreach (string probe in new string[] { "indefinite", "vessels", "vessel",
            "<color=#3DB1FF>{0}/{1} - </color><color=#9EE4FF>{2:0}</color><color=#3DB1FF> supplies (</color><color=#9EE4FF>{3:0.0}</color><color=#3DB1FF>/day) hab for </color><color=#9EE4FF>{4}</color>",
            "Supplies", "ElectricCharge" })
        {
            List<CodeInstruction> input2 = new List<CodeInstruction>();
            input2.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ldstr, probe));
            input2.Add(new CodeInstruction(System.Reflection.Emit.OpCodes.Ret));
            IEnumerable<CodeInstruction> output2 = (IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[] { input2, vesselStats });
            string got2 = null;
            foreach (CodeInstruction ci in output2) { if (ci.opcode == System.Reflection.Emit.OpCodes.Ldstr) got2 = (string)ci.operand; }
            Console.WriteLine("   '" + probe.Substring(0, Math.Min(probe.Length, 40)) + "' -> '" + got2 + "'");
        }

        Console.WriteLine("--- срезание грамматических маркеров KSP ---");
        MethodInfo strip = ru.GetMethod("StripGender");
        foreach (string probe in new string[] { "Электроэнергия^N", "электрический заряд^m", "Припасы", "Мульча^F" })
        {
            Console.WriteLine("   '" + probe + "' -> '" + strip.Invoke(null, new object[] { probe }) + "'");
        }
    }

    static MethodBase FindMethod(Assembly asm, string typeName, string methodName)
    {
        foreach (Type t in asm.GetTypes())
        {
            if (t.Name != typeName) continue;
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (m.Name == methodName) return m;
            }
        }
        return null;
    }

    static void Print(List<string> literals)
    {
        foreach (string s in literals)
        {
            if (s.Length > 1) Console.WriteLine("   " + s);
        }
    }

    static void Check(List<string> literals, params string[] mustStay)
    {
        foreach (string key in mustStay)
        {
            Console.WriteLine("   " + key + " остался ключом: " + literals.Contains(key));
        }
    }
}
