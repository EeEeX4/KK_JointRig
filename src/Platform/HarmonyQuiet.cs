using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace KK_KneeRig
{
    /// <summary>
    /// 静音 HarmonyX 的 GetTypesFromAssembly 刷屏。
    ///
    /// 背景：KKRagdollRevamp、ScriptLoader、VideoExport 三个 DLL 里有类型加载不上
    /// （它们引用的 BepInEx 版本是 5.3.0 / 5.4.22，当前是 5.4.23.5）。HarmonyX 的
    /// AccessTools.GetTypesFromAssembly 每次被调用都会重新 Assembly.GetTypes() 一遍，
    /// 失败就打印一条 warning 加三行栈。运行期 VNGE 的 IronPython 控制台每执行一次
    /// 脚本都会触发全程序集扫描，实测一次会话刷出 2071 条 warning、3743 行栈，
    /// 占 LogOutput.log 的 90%，真正有用的日志只剩 659 行。
    ///
    /// 这里把结果按 Assembly 缓存：第一次自己 try/catch 取非 null 类型，之后直接返回。
    /// 语义与原实现一致（原实现失败时也是返回 e.Types 里的非 null 项），只是不再重复
    /// 打印。缓存后同时省掉每次扫描的 GetTypes 开销。
    ///
    /// 注意：前缀返回 false 会跳过原方法，所以这里必须完整复刻原行为，否则会改变
    /// 其他插件的反射结果。
    /// </summary>
    [HarmonyPatch(typeof(AccessTools), "GetTypesFromAssembly", new Type[] { typeof(Assembly) })]
    internal static class PatchQuietTypes
    {
        private static readonly Dictionary<Assembly, Type[]> Cache = new Dictionary<Assembly, Type[]>();
        private static readonly object Sync = new object();

        private static bool Prefix(Assembly assembly, ref Type[] __result)
        {
            if (assembly == null)
            {
                __result = new Type[0];
                return false;
            }

            Type[] cached;
            lock (Sync)
            {
                if (Cache.TryGetValue(assembly, out cached))
                {
                    __result = cached;
                    return false;
                }
            }

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                List<Type> keep = new List<Type>();
                Type[] raw = e.Types;
                if (raw != null)
                {
                    for (int i = 0; i < raw.Length; i++)
                    {
                        if (raw[i] != null) keep.Add(raw[i]);
                    }
                }
                types = keep.ToArray();
            }
            catch (Exception)
            {
                types = new Type[0];
            }

            lock (Sync)
            {
                Cache[assembly] = types;
            }
            __result = types;
            return false;
        }
    }
}
