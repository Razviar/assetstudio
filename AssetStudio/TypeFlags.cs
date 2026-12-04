using Newtonsoft.Json;
using System;
using System.Collections.Generic;

namespace AssetStudio;
public static class TypeFlags
{
    private static Dictionary<ClassIDType, (bool, bool)> Types;

    public static void SetTypes(Dictionary<ClassIDType, (bool, bool)> types)
    {
        Types = types;
    }

    public static void SetType(ClassIDType type, bool parse, bool export)
    {
        Types ??= new Dictionary<ClassIDType, (bool, bool)>();
        Types[type] = (parse, export);
    }

    /// <summary>
    /// Saved type flags (JSON, as the "types" setting holds them) with every type the default flags have and the
    /// saved ones lack added, set as the defaults set it: a type added to the defaults after the settings were
    /// saved (Texture2DArray, for one) is then parsed and exported as for a new user, and can be turned off.
    /// Saved flags that have every type come back as they were.
    /// </summary>
    public static string AddMissingTypes(string saved, string defaults)
    {
        if (string.IsNullOrEmpty(saved) || string.IsNullOrEmpty(defaults))
        {
            return saved;
        }
        Dictionary<ClassIDType, (bool, bool)> savedTypes;
        Dictionary<ClassIDType, (bool, bool)> defaultTypes;
        try
        {
            savedTypes = JsonConvert.DeserializeObject<Dictionary<ClassIDType, (bool, bool)>>(saved);
            defaultTypes = JsonConvert.DeserializeObject<Dictionary<ClassIDType, (bool, bool)>>(defaults);
        }
        catch (JsonException)
        {
            return saved;
        }
        if (savedTypes == null || defaultTypes == null)
        {
            return saved;
        }
        var added = false;
        foreach (var (type, flags) in defaultTypes)
        {
            if (savedTypes.TryAdd(type, flags))
            {
                added = true;
            }
        }
        return added ? JsonConvert.SerializeObject(savedTypes) : saved;
    }

    public static bool CanParse(this ClassIDType type)
    {
        if (Types == null)
        {
            return true;
        }
        else if (Types.TryGetValue(type, out var param))
        {
            return param.Item1;
        }

        return false;
    }

    public static bool CanExport(this ClassIDType type)
    {
        if (Types == null)
        {
            return true;
        }
        else if (Types.TryGetValue(type, out var param))
        {
            return param.Item2;
        }

        return false;
    }
}

[Flags]
public enum TypeFlag
{
    None,
    Parse,
    Export,
    Both = Parse | Export,
}