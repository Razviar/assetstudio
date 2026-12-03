using System.Collections.Concurrent;
using System.Collections.Generic;

namespace AssetStudio
{
    public static class MonoBehaviourConverter
    {
        // One warning per script class, not one per object: a game without type trees can have thousands
        private static readonly ConcurrentDictionary<string, bool> warnedScripts = new();

        public static TypeTree ConvertToTypeTree(this MonoBehaviour m_MonoBehaviour, AssemblyLoader assemblyLoader)
        {
            var m_Type = new TypeTree();
            m_Type.m_Nodes = new List<TypeTreeNode>();
            var helper = new SerializedTypeHelper(m_MonoBehaviour.version);
            helper.AddMonoBehaviour(m_Type.m_Nodes, 0);
            if (m_MonoBehaviour.m_Script.TryGet(out var m_Script))
            {
                var fullName = string.IsNullOrEmpty(m_Script.m_Namespace) ? m_Script.m_ClassName : $"{m_Script.m_Namespace}.{m_Script.m_ClassName}";
                var typeDef = assemblyLoader.GetTypeDefinition(m_Script.m_AssemblyName, fullName);
                if (typeDef != null)
                {
                    var typeDefinitionConverter = new TypeDefinitionConverter(typeDef, helper, 1);
                    m_Type.m_Nodes.AddRange(typeDefinitionConverter.ConvertToTypeTreeNodes());
                }
                else if (warnedScripts.TryAdd($"{m_Script.m_AssemblyName}/{fullName}", true))
                {
                    var why = assemblyLoader.Loaded ? $"{fullName} is not in {m_Script.m_AssemblyName} in the assembly folder" : "no assembly folder (--dummy_dlls) is loaded";
                    Logger.Warning($"MonoBehaviour \"{m_MonoBehaviour.m_Name}\" (script {fullName}) has no type tree in its file and {why}: only m_Name, m_Script, m_Enabled and m_GameObject are exported for objects of this script");
                }
            }
            else if (warnedScripts.TryAdd("<unresolved m_Script>", true))
            {
                Logger.Warning($"MonoBehaviour \"{m_MonoBehaviour.m_Name}\" has no type tree in its file and its m_Script cannot be resolved: only the base fields are exported for it and others like it");
            }
            return m_Type;
        }
    }
}
