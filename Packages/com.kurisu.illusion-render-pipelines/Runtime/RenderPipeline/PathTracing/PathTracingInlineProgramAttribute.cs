using System;

namespace Illusion.Rendering.PathTracing
{
    // Declares an inline ray tracing program for Tools/IllusionRP/Generate Inline Evaluators to compile, so that other packages
    // can trace and shade hits without IllusionRP knowing about them. The program is then found by name in
    // PathTracingInlineRegistry.Find. The consumer is an HLSL file that defines `void Entry(uint2 pixel)`, dispatched once per
    // pixel of the size passed to PathTracingInlineDispatcher.Dispatch.
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class PathTracingInlineProgramAttribute : Attribute
    {
        public string Name { get; }
        public string Consumer { get; }
        public string Entry { get; }

        // Whether hits run the materials' evaluators. Programs that only trace visibility leave them out and build faster.
        public bool Materials { get; set; } = true;

        // Whether the program uses 16-bit types (-enable-16bit-types).
        public bool Native16 { get; set; }

        // Whether only the Vulkan backend needs the program, for example because Direct3D 12 has a ray tracing shader for it.
        public bool VulkanOnly { get; set; }

        public PathTracingInlineProgramAttribute(string name, string consumer, string entry)
        {
            Name = name;
            Consumer = consumer;
            Entry = entry;
        }
    }
}
