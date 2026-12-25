using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;

namespace Illusion.Rendering.Editor
{
    /// <summary>
    /// The shader files that a set of root files include, directly or through other files. Their contents go into the
    /// regeneration key, so that editing a shader no inline program uses doesn't rebuild every program.
    /// Conditions aren't evaluated: a file included in an inactive #if branch counts too, which can only cause an
    /// unnecessary rebuild, never a missed one.
    /// </summary>
    internal sealed class PathTracingInlineSources
    {
        private static readonly Regex s_Include = new(@"^[ \t]*#[ \t]*include(?:_with_pragmas)?[ \t]+[""<]([^"">]+)["">]",
            RegexOptions.Compiled | RegexOptions.Multiline);

        private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
        private readonly List<string> _contents = new();

        /// <param name="roots">Project paths, such as "Packages/com.example/Shaders/Example.hlsl".</param>
        public PathTracingInlineSources(IEnumerable<string> roots)
        {
            foreach (string root in roots.Distinct().OrderBy(path => path, StringComparer.Ordinal))
            {
                string file = PhysicalPath(root);
                if (!File.Exists(file))
                    throw new FileNotFoundException($"Inline ray tracing source '{root}' does not exist.", root);
                Visit(file);
            }
        }

        /// <summary>The contents of every file, in an order that only depends on the roots and the includes.</summary>
        public string Contents => string.Concat(_contents);

        public bool Contains(string projectPath) => _visited.Contains(PhysicalPath(projectPath));

        private void Visit(string file)
        {
            if (!_visited.Add(file))
                return;
            string text = File.ReadAllText(file);
            _contents.Add(text);
            foreach (Match match in s_Include.Matches(text))
            {
                string included = Resolve(match.Groups[1].Value, Path.GetDirectoryName(file));
                // Files that aren't found belong to an inactive branch or ship with the Unity editor (CGIncludes).
                if (included != null)
                    Visit(included);
            }
        }

        // Tries the including file's folder first, like the compiler, then the project root.
        private static string Resolve(string include, string folder)
        {
            string relative = Path.GetFullPath(Path.Combine(folder, include));
            if (File.Exists(relative))
                return relative;
            string fromProject = PhysicalPath(include);
            return File.Exists(fromProject) ? fromProject : null;
        }

        private static string PhysicalPath(string projectPath) => Path.GetFullPath(FileUtil.GetPhysicalPath(projectPath));
    }
}
