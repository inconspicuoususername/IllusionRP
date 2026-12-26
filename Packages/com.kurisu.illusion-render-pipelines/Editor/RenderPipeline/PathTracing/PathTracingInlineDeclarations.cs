using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Illusion.Rendering.PathTracing;

namespace Illusion.Rendering.Editor
{
    // The inline programs that loaded assemblies declare with PathTracingInlineProgramAttribute.
    internal static class PathTracingInlineDeclarations
    {
        // The programs to generate for a backend.
        public static PathTracingInlineProgramAttribute[] All(bool vulkan)
        {
            var declared = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic)
                .SelectMany(a => a.GetCustomAttributes<PathTracingInlineProgramAttribute>())
                .Where(d => vulkan || !d.VulkanOnly)
                .OrderBy(d => d.Name, StringComparer.Ordinal).ToArray();
            var duplicate = declared.GroupBy(d => d.Name).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null)
                throw new InvalidOperationException($"Inline program '{duplicate.Key}' is declared more than once.");
            return declared;
        }

        // Changes whenever a declaration does, so the generator doesn't reuse programs from before.
        public static string Key(IEnumerable<PathTracingInlineProgramAttribute> declared)
        {
            return string.Join(";", declared.Select(d => $"{d.Name},{d.Consumer},{d.Entry},{d.Materials},{d.Native16}"));
        }
    }
}
