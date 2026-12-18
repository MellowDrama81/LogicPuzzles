using System.Numerics;
using System.Runtime.InteropServices;
using Gate.Rendering;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkSemaphore = Silk.NET.Vulkan.Semaphore;

namespace Not.Render;

[StructLayout(LayoutKind.Sequential)]
public struct Vertex3D
{
    public float X, Y, Z, NX, NY, NZ, R, G, B, A;
}

[StructLayout(LayoutKind.Sequential)]
struct MeshPush
{
    public Matrix4x4 ViewProj;
    public Vector4 Light;
    public Vector4 Eye;
}

/// <summary>
/// Draws one frame in three passes over the same render target (4x MSAA when available): opaque lit triangles with
/// a depth buffer, then see-through ones that test depth but don't write it, then the 2D overlay (the HUD) on top,
/// using the shared 2D shaders. Built on the same plan as the shared <see cref="VulkanRenderer"/>, with depth added.
/// </summary>
public sealed unsafe class Renderer3D : IDisposable
{
    const int FramesInFlight = 2;

    readonly IWindow _window;
    readonly Vk _vk;
    Instance _instance;
    ExtDebugUtils? _debugUtils;
    DebugUtilsMessengerEXT _messenger;
    DebugUtilsMessengerCallbackFunctionEXT? _debugCallback;

    KhrSurface _khrSurface = null!;
    SurfaceKHR _surface;
    PhysicalDevice _physical;
    Device _device;
    uint _queueFamily;
    Queue _queue;

    KhrSwapchain _khrSwapchain = null!;
    SwapchainKHR _swapchain;
    Format _format;
    ColorSpaceKHR _colorSpace;
    Format _depthFormat;
    Extent2D _extent;
    Image[] _swapImages = [];
    ImageView[] _swapViews = [];
    Framebuffer[] _framebuffers = [];
    VkSemaphore[] _renderFinished = [];

    SampleCountFlags _samples = SampleCountFlags.Count1Bit;
    Image _msaaImage, _depthImage;
    DeviceMemory _msaaMemory, _depthMemory;
    ImageView _msaaView, _depthView;

    RenderPass _renderPass;
    PipelineLayout _layout3D, _layout2D;
    Pipeline _opaque, _transparent, _overlay;

    CommandPool _commandPool;
    readonly CommandBuffer[] _commandBuffers = new CommandBuffer[FramesInFlight];
    readonly VkSemaphore[] _imageAvailable = new VkSemaphore[FramesInFlight];
    readonly Fence[] _inFlight = new Fence[FramesInFlight];

    readonly VkBuffer[] _vertexBuffers = new VkBuffer[FramesInFlight];
    readonly DeviceMemory[] _vertexMemory = new DeviceMemory[FramesInFlight];
    readonly nint[] _vertexMapped = new nint[FramesInFlight];
    readonly ulong[] _vertexCapacity = new ulong[FramesInFlight];

    int _frame;
    bool _resized;
    bool _disposed;

    public string DeviceName { get; private set; } = "";
    public bool Msaa => _samples != SampleCountFlags.Count1Bit;

    public Renderer3D(IWindow window, bool validation)
    {
        _window = window;
        _vk = Vk.GetApi();
        if (window.VkSurface is null)
            throw new PlatformNotSupportedException("The window does not support Vulkan surfaces.");

        CreateInstance(validation);
        if (!_vk.TryGetInstanceExtension(_instance, out _khrSurface))
            throw new NotSupportedException("VK_KHR_surface is not available.");
        _surface = window.VkSurface.Create<AllocationCallbacks>(_instance.ToHandle(), null).ToSurface();

        PickPhysicalDevice();
        CreateDevice();
        ChooseFormats();
        CreateRenderPass();
        CreatePipelines();
        CreateSwapchain();
        CreateCommandsAndSync();

        _window.FramebufferResize += _ => _resized = true;
    }

    // ------------------------------------------------------------------ setup

    void CreateInstance(bool validation)
    {
        var extensions = new List<string>();
        var windowExts = _window.VkSurface!.GetRequiredExtensions(out uint windowExtCount);
        for (int i = 0; i < windowExtCount; i++)
            extensions.Add(SilkMarshal.PtrToString((nint)windowExts[i])!);

        var layers = new List<string>();
        if (validation)
        {
            if (InstanceLayerAvailable("VK_LAYER_KHRONOS_validation"))
            {
                layers.Add("VK_LAYER_KHRONOS_validation");
                extensions.Add(ExtDebugUtils.ExtensionName);
            }
            else Console.WriteLine("[vulkan] validation requested but VK_LAYER_KHRONOS_validation is not installed");
        }

        var appName = (byte*)SilkMarshal.StringToPtr("Not");
        var extPtr = (byte**)SilkMarshal.StringArrayToPtr(extensions);
        var layerPtr = (byte**)SilkMarshal.StringArrayToPtr(layers);
        try
        {
            var appInfo = new ApplicationInfo
            {
                SType = StructureType.ApplicationInfo,
                PApplicationName = appName,
                ApplicationVersion = new Version32(1, 0, 0),
                PEngineName = appName,
                EngineVersion = new Version32(1, 0, 0),
                ApiVersion = Vk.Version11,
            };
            var createInfo = new InstanceCreateInfo
            {
                SType = StructureType.InstanceCreateInfo,
                PApplicationInfo = &appInfo,
                EnabledExtensionCount = (uint)extensions.Count,
                PpEnabledExtensionNames = extPtr,
                EnabledLayerCount = (uint)layers.Count,
                PpEnabledLayerNames = layerPtr,
            };
            Check(_vk.CreateInstance(in createInfo, null, out _instance), "vkCreateInstance");
        }
        finally
        {
            SilkMarshal.Free((nint)appName);
            SilkMarshal.Free((nint)extPtr);
            SilkMarshal.Free((nint)layerPtr);
        }

        if (layers.Count > 0 && _vk.TryGetInstanceExtension(_instance, out ExtDebugUtils debugUtils))
        {
            _debugUtils = debugUtils;
            _debugCallback = DebugCallback;
            var info = new DebugUtilsMessengerCreateInfoEXT
            {
                SType = StructureType.DebugUtilsMessengerCreateInfoExt,
                MessageSeverity = DebugUtilsMessageSeverityFlagsEXT.WarningBitExt | DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt,
                MessageType = DebugUtilsMessageTypeFlagsEXT.GeneralBitExt | DebugUtilsMessageTypeFlagsEXT.ValidationBitExt | DebugUtilsMessageTypeFlagsEXT.PerformanceBitExt,
                PfnUserCallback = _debugCallback,
            };
            Check(_debugUtils.CreateDebugUtilsMessenger(_instance, in info, null, out _messenger), "vkCreateDebugUtilsMessengerEXT");
        }
    }

    static uint DebugCallback(DebugUtilsMessageSeverityFlagsEXT severity, DebugUtilsMessageTypeFlagsEXT type,
        DebugUtilsMessengerCallbackDataEXT* data, void* user)
    {
        Console.WriteLine($"[vulkan {severity}] {SilkMarshal.PtrToString((nint)data->PMessage)}");
        return Vk.False;
    }

    bool InstanceLayerAvailable(string name)
    {
        uint count = 0;
        _vk.EnumerateInstanceLayerProperties(ref count, null);
        var props = new LayerProperties[count];
        fixed (LayerProperties* p = props)
            _vk.EnumerateInstanceLayerProperties(ref count, p);
        for (int i = 0; i < props.Length; i++)
        {
            var layer = props[i];
            if (SilkMarshal.PtrToString((nint)layer.LayerName) == name) return true;
        }
        return false;
    }

    void PickPhysicalDevice()
    {
        int bestScore = -1;
        foreach (var pd in _vk.GetPhysicalDevices(_instance))
        {
            if (!FindQueueFamily(pd, out uint family)) continue;
            if (!SupportsSwapchain(pd)) continue;

            _vk.GetPhysicalDeviceProperties(pd, out var props);
            int score = props.DeviceType switch
            {
                PhysicalDeviceType.DiscreteGpu => 3,
                PhysicalDeviceType.IntegratedGpu => 2,
                _ => 1,
            };
            if (score <= bestScore) continue;

            bestScore = score;
            _physical = pd;
            _queueFamily = family;
            DeviceName = SilkMarshal.PtrToString((nint)props.DeviceName) ?? "unknown";
            var counts = props.Limits.FramebufferColorSampleCounts & props.Limits.FramebufferDepthSampleCounts;
            _samples = (counts & SampleCountFlags.Count4Bit) != 0 ? SampleCountFlags.Count4Bit : SampleCountFlags.Count1Bit;
        }
        if (bestScore < 0) throw new NotSupportedException("No Vulkan device with graphics + present support was found.");
    }

    bool FindQueueFamily(PhysicalDevice pd, out uint family)
    {
        uint count = 0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(pd, ref count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* p = families)
            _vk.GetPhysicalDeviceQueueFamilyProperties(pd, ref count, p);

        for (uint i = 0; i < count; i++)
        {
            if ((families[i].QueueFlags & QueueFlags.GraphicsBit) == 0) continue;
            _khrSurface.GetPhysicalDeviceSurfaceSupport(pd, i, _surface, out Bool32 present);
            if (present) { family = i; return true; }
        }
        family = 0;
        return false;
    }

    bool SupportsSwapchain(PhysicalDevice pd)
    {
        uint count = 0;
        _vk.EnumerateDeviceExtensionProperties(pd, (byte*)null, ref count, null);
        var props = new ExtensionProperties[count];
        fixed (ExtensionProperties* p = props)
            _vk.EnumerateDeviceExtensionProperties(pd, (byte*)null, ref count, p);
        for (int i = 0; i < props.Length; i++)
        {
            var ext = props[i];
            if (SilkMarshal.PtrToString((nint)ext.ExtensionName) == KhrSwapchain.ExtensionName) return true;
        }
        return false;
    }

    void CreateDevice()
    {
        float priority = 1f;
        var queueInfo = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = _queueFamily,
            QueueCount = 1,
            PQueuePriorities = &priority,
        };
        var features = new PhysicalDeviceFeatures();
        var extPtr = (byte**)SilkMarshal.StringArrayToPtr(new[] { KhrSwapchain.ExtensionName });
        try
        {
            var info = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                QueueCreateInfoCount = 1,
                PQueueCreateInfos = &queueInfo,
                PEnabledFeatures = &features,
                EnabledExtensionCount = 1,
                PpEnabledExtensionNames = extPtr,
            };
            Check(_vk.CreateDevice(_physical, in info, null, out _device), "vkCreateDevice");
        }
        finally
        {
            SilkMarshal.Free((nint)extPtr);
        }

        _vk.GetDeviceQueue(_device, _queueFamily, 0, out _queue);
        if (!_vk.TryGetDeviceExtension(_instance, _device, out _khrSwapchain))
            throw new NotSupportedException("VK_KHR_swapchain is not available.");
    }

    void ChooseFormats()
    {
        uint count = 0;
        _khrSurface.GetPhysicalDeviceSurfaceFormats(_physical, _surface, ref count, null);
        var formats = new SurfaceFormatKHR[count];
        fixed (SurfaceFormatKHR* p = formats)
            _khrSurface.GetPhysicalDeviceSurfaceFormats(_physical, _surface, ref count, p);

        // UNORM on purpose: colors in the game are authored as display values, no gamma conversion.
        var pick = formats[0];
        foreach (var f in formats)
        {
            if ((f.Format == Format.B8G8R8A8Unorm || f.Format == Format.R8G8B8A8Unorm) &&
                f.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
            {
                pick = f;
                break;
            }
        }
        _format = pick.Format;
        _colorSpace = pick.ColorSpace;

        _depthFormat = Format.Undefined;
        foreach (var f in new[] { Format.D32Sfloat, Format.D24UnormS8Uint, Format.D16Unorm })
        {
            _vk.GetPhysicalDeviceFormatProperties(_physical, f, out var props);
            if ((props.OptimalTilingFeatures & FormatFeatureFlags.DepthStencilAttachmentBit) != 0) { _depthFormat = f; break; }
        }
        if (_depthFormat == Format.Undefined) throw new NotSupportedException("No depth buffer format is available.");
    }

    void CreateRenderPass()
    {
        bool msaa = Msaa;
        var attachments = stackalloc AttachmentDescription[3];
        attachments[0] = new AttachmentDescription
        {
            Format = _format,
            Samples = _samples,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = msaa ? AttachmentStoreOp.DontCare : AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = msaa ? ImageLayout.ColorAttachmentOptimal : ImageLayout.PresentSrcKhr,
        };
        attachments[1] = new AttachmentDescription
        {
            Format = _depthFormat,
            Samples = _samples,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.DontCare,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.DepthStencilAttachmentOptimal,
        };
        attachments[2] = new AttachmentDescription
        {
            Format = _format,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.DontCare,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.PresentSrcKhr,
        };

        var colorRef = new AttachmentReference { Attachment = 0, Layout = ImageLayout.ColorAttachmentOptimal };
        var depthRef = new AttachmentReference { Attachment = 1, Layout = ImageLayout.DepthStencilAttachmentOptimal };
        var resolveRef = new AttachmentReference { Attachment = 2, Layout = ImageLayout.ColorAttachmentOptimal };
        var subpass = new SubpassDescription
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef,
            PDepthStencilAttachment = &depthRef,
            PResolveAttachments = msaa ? &resolveRef : null,
        };
        var stages = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
        var dependency = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = stages,
            SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
            DstStageMask = stages,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.DepthStencilAttachmentReadBit,
        };
        var info = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = msaa ? 3u : 2u,
            PAttachments = attachments,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dependency,
        };
        Check(_vk.CreateRenderPass(_device, in info, null, out _renderPass), "vkCreateRenderPass");
    }

    void CreatePipelines()
    {
        var range3D = new PushConstantRange
        {
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            Offset = 0,
            Size = (uint)sizeof(MeshPush),
        };
        var info3D = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, PushConstantRangeCount = 1, PPushConstantRanges = &range3D };
        Check(_vk.CreatePipelineLayout(_device, in info3D, null, out _layout3D), "vkCreatePipelineLayout");

        var range2D = new PushConstantRange { StageFlags = ShaderStageFlags.VertexBit, Offset = 0, Size = 8 };
        var info2D = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, PushConstantRangeCount = 1, PPushConstantRanges = &range2D };
        Check(_vk.CreatePipelineLayout(_device, in info2D, null, out _layout2D), "vkCreatePipelineLayout");

        _opaque = CreatePipeline("mesh", _layout3D, mesh: true, depthTest: true, depthWrite: true);
        _transparent = CreatePipeline("mesh", _layout3D, mesh: true, depthTest: true, depthWrite: false);
        _overlay = CreatePipeline("shape", _layout2D, mesh: false, depthTest: false, depthWrite: false);
    }

    Pipeline CreatePipeline(string shader, PipelineLayout layout, bool mesh, bool depthTest, bool depthWrite)
    {
        var vert = CreateShaderModule(LoadResource($"{shader}.vert.spv"));
        var frag = CreateShaderModule(LoadResource($"{shader}.frag.spv"));
        var entry = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var stages = stackalloc PipelineShaderStageCreateInfo[2];
            stages[0] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.VertexBit, Module = vert, PName = entry };
            stages[1] = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.FragmentBit, Module = frag, PName = entry };

            var binding = new VertexInputBindingDescription
            {
                Binding = 0,
                Stride = (uint)(mesh ? sizeof(Vertex3D) : sizeof(Vertex)),
                InputRate = VertexInputRate.Vertex,
            };
            var attrs = stackalloc VertexInputAttributeDescription[3];
            uint attrCount;
            if (mesh)
            {
                attrs[0] = new VertexInputAttributeDescription { Location = 0, Binding = 0, Format = Format.R32G32B32Sfloat, Offset = 0 };
                attrs[1] = new VertexInputAttributeDescription { Location = 1, Binding = 0, Format = Format.R32G32B32Sfloat, Offset = 12 };
                attrs[2] = new VertexInputAttributeDescription { Location = 2, Binding = 0, Format = Format.R32G32B32A32Sfloat, Offset = 24 };
                attrCount = 3;
            }
            else
            {
                attrs[0] = new VertexInputAttributeDescription { Location = 0, Binding = 0, Format = Format.R32G32Sfloat, Offset = 0 };
                attrs[1] = new VertexInputAttributeDescription { Location = 1, Binding = 0, Format = Format.R32G32B32A32Sfloat, Offset = 8 };
                attrCount = 2;
            }

            var vertexInput = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = attrCount,
                PVertexAttributeDescriptions = attrs,
            };
            var inputAssembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList,
            };
            var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
            var raster = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = PolygonMode.Fill,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.Clockwise,
                LineWidth = 1f,
            };
            var multisample = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = _samples };
            var depth = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = depthTest,
                DepthWriteEnable = depthWrite,
                DepthCompareOp = CompareOp.LessOrEqual,
            };
            var blendAttachment = new PipelineColorBlendAttachmentState
            {
                BlendEnable = true,
                SrcColorBlendFactor = BlendFactor.SrcAlpha,
                DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
                ColorBlendOp = BlendOp.Add,
                SrcAlphaBlendFactor = BlendFactor.One,
                DstAlphaBlendFactor = BlendFactor.OneMinusSrcAlpha,
                AlphaBlendOp = BlendOp.Add,
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            };
            var blend = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &blendAttachment };
            var dynamicStates = stackalloc DynamicState[2] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = 2, PDynamicStates = dynamicStates };

            var info = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = stages,
                PVertexInputState = &vertexInput,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &raster,
                PMultisampleState = &multisample,
                PDepthStencilState = &depth,
                PColorBlendState = &blend,
                PDynamicState = &dynamicState,
                Layout = layout,
                RenderPass = _renderPass,
                Subpass = 0,
            };
            Check(_vk.CreateGraphicsPipelines(_device, default, 1, in info, null, out var pipeline), "vkCreateGraphicsPipelines");
            return pipeline;
        }
        finally
        {
            SilkMarshal.Free((nint)entry);
            _vk.DestroyShaderModule(_device, vert, null);
            _vk.DestroyShaderModule(_device, frag, null);
        }
    }

    ShaderModule CreateShaderModule(byte[] code)
    {
        fixed (byte* p = code)
        {
            var info = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)p };
            Check(_vk.CreateShaderModule(_device, in info, null, out var module), "vkCreateShaderModule");
            return module;
        }
    }

    static byte[] LoadResource(string name)
    {
        using var stream = typeof(Renderer3D).Assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"Embedded shader '{name}' not found (was glslc run?)");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    void CreateSwapchain()
    {
        _khrSurface.GetPhysicalDeviceSurfaceCapabilities(_physical, _surface, out var caps);
        var fb = _window.FramebufferSize;
        if (caps.CurrentExtent.Width != uint.MaxValue) _extent = caps.CurrentExtent;
        else
        {
            _extent = new Extent2D
            {
                Width = Math.Clamp((uint)Math.Max(fb.X, 1), caps.MinImageExtent.Width, caps.MaxImageExtent.Width),
                Height = Math.Clamp((uint)Math.Max(fb.Y, 1), caps.MinImageExtent.Height, caps.MaxImageExtent.Height),
            };
        }

        uint imageCount = caps.MinImageCount + 1;
        if (caps.MaxImageCount > 0 && imageCount > caps.MaxImageCount) imageCount = caps.MaxImageCount;

        var info = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = _surface,
            MinImageCount = imageCount,
            ImageFormat = _format,
            ImageColorSpace = _colorSpace,
            ImageExtent = _extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = SharingMode.Exclusive,
            PreTransform = caps.CurrentTransform,
            CompositeAlpha = (caps.SupportedCompositeAlpha & CompositeAlphaFlagsKHR.OpaqueBitKhr) != 0
                ? CompositeAlphaFlagsKHR.OpaqueBitKhr
                : CompositeAlphaFlagsKHR.InheritBitKhr,
            PresentMode = PresentModeKHR.FifoKhr,
            Clipped = true,
        };
        Check(_khrSwapchain.CreateSwapchain(_device, in info, null, out _swapchain), "vkCreateSwapchainKHR");

        uint count = 0;
        _khrSwapchain.GetSwapchainImages(_device, _swapchain, ref count, null);
        _swapImages = new Image[count];
        fixed (Image* p = _swapImages)
            _khrSwapchain.GetSwapchainImages(_device, _swapchain, ref count, p);

        _swapViews = new ImageView[count];
        for (int i = 0; i < count; i++)
            _swapViews[i] = CreateImageView(_swapImages[i], _format, ImageAspectFlags.ColorBit);

        if (Msaa)
            (_msaaImage, _msaaMemory, _msaaView) = CreateTarget(_format, ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransientAttachmentBit, ImageAspectFlags.ColorBit);
        (_depthImage, _depthMemory, _depthView) = CreateTarget(_depthFormat, ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.TransientAttachmentBit, ImageAspectFlags.DepthBit);

        _framebuffers = new Framebuffer[count];
        var views = stackalloc ImageView[3];
        for (int i = 0; i < count; i++)
        {
            uint attachmentCount;
            if (Msaa) { views[0] = _msaaView; views[1] = _depthView; views[2] = _swapViews[i]; attachmentCount = 3; }
            else { views[0] = _swapViews[i]; views[1] = _depthView; attachmentCount = 2; }
            var fbInfo = new FramebufferCreateInfo
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = _renderPass,
                AttachmentCount = attachmentCount,
                PAttachments = views,
                Width = _extent.Width,
                Height = _extent.Height,
                Layers = 1,
            };
            Check(_vk.CreateFramebuffer(_device, in fbInfo, null, out _framebuffers[i]), "vkCreateFramebuffer");
        }

        _renderFinished = new VkSemaphore[count];
        var semInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        for (int i = 0; i < count; i++)
            Check(_vk.CreateSemaphore(_device, in semInfo, null, out _renderFinished[i]), "vkCreateSemaphore");
    }

    (Image, DeviceMemory, ImageView) CreateTarget(Format format, ImageUsageFlags usage, ImageAspectFlags aspect)
    {
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = format,
            Extent = new Extent3D { Width = _extent.Width, Height = _extent.Height, Depth = 1 },
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = _samples,
            Tiling = ImageTiling.Optimal,
            Usage = usage,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        Check(_vk.CreateImage(_device, in info, null, out var image), "vkCreateImage");
        _vk.GetImageMemoryRequirements(_device, image, out var req);

        uint type = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.LazilyAllocatedBit, throwIfMissing: false);
        if (type == uint.MaxValue) type = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
        var alloc = new MemoryAllocateInfo { SType = StructureType.MemoryAllocateInfo, AllocationSize = req.Size, MemoryTypeIndex = type };
        Check(_vk.AllocateMemory(_device, in alloc, null, out var memory), "vkAllocateMemory");
        Check(_vk.BindImageMemory(_device, image, memory, 0), "vkBindImageMemory");
        return (image, memory, CreateImageView(image, format, aspect));
    }

    ImageView CreateImageView(Image image, Format format, ImageAspectFlags aspect)
    {
        var info = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange { AspectMask = aspect, BaseMipLevel = 0, LevelCount = 1, BaseArrayLayer = 0, LayerCount = 1 },
        };
        Check(_vk.CreateImageView(_device, in info, null, out var view), "vkCreateImageView");
        return view;
    }

    uint FindMemoryType(uint typeBits, MemoryPropertyFlags flags, bool throwIfMissing = true)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physical, out var props);
        for (int i = 0; i < props.MemoryTypeCount; i++)
            if ((typeBits & (1u << i)) != 0 && (props.MemoryTypes[i].PropertyFlags & flags) == flags)
                return (uint)i;
        if (throwIfMissing) throw new NotSupportedException($"No memory type with {flags}");
        return uint.MaxValue;
    }

    void CreateCommandsAndSync()
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            QueueFamilyIndex = _queueFamily,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
        };
        Check(_vk.CreateCommandPool(_device, in poolInfo, null, out _commandPool), "vkCreateCommandPool");

        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = FramesInFlight,
        };
        fixed (CommandBuffer* p = _commandBuffers)
            Check(_vk.AllocateCommandBuffers(_device, in allocInfo, p), "vkAllocateCommandBuffers");

        var semInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
        for (int i = 0; i < FramesInFlight; i++)
        {
            Check(_vk.CreateSemaphore(_device, in semInfo, null, out _imageAvailable[i]), "vkCreateSemaphore");
            Check(_vk.CreateFence(_device, in fenceInfo, null, out _inFlight[i]), "vkCreateFence");
        }
    }

    void DestroyTarget(ref Image image, ref DeviceMemory memory, ref ImageView view)
    {
        if (view.Handle == 0) return;
        _vk.DestroyImageView(_device, view, null);
        _vk.DestroyImage(_device, image, null);
        _vk.FreeMemory(_device, memory, null);
        view = default; image = default; memory = default;
    }

    void DestroySwapchain()
    {
        foreach (var s in _renderFinished) _vk.DestroySemaphore(_device, s, null);
        foreach (var f in _framebuffers) _vk.DestroyFramebuffer(_device, f, null);
        foreach (var v in _swapViews) _vk.DestroyImageView(_device, v, null);
        DestroyTarget(ref _msaaImage, ref _msaaMemory, ref _msaaView);
        DestroyTarget(ref _depthImage, ref _depthMemory, ref _depthView);
        _khrSwapchain.DestroySwapchain(_device, _swapchain, null);
        _renderFinished = []; _framebuffers = []; _swapViews = []; _swapImages = [];
    }

    void RecreateSwapchain()
    {
        var fb = _window.FramebufferSize;
        if (fb.X <= 0 || fb.Y <= 0) return; // minimized; try again next frame
        _vk.DeviceWaitIdle(_device);
        DestroySwapchain();
        CreateSwapchain();
        _resized = false;
    }

    void EnsureVertexCapacity(int frame, ulong bytes)
    {
        if (_vertexCapacity[frame] >= bytes) return;
        if (_vertexCapacity[frame] > 0)
        {
            _vk.UnmapMemory(_device, _vertexMemory[frame]);
            _vk.DestroyBuffer(_device, _vertexBuffers[frame], null);
            _vk.FreeMemory(_device, _vertexMemory[frame], null);
        }

        ulong capacity = 1 << 22;
        while (capacity < bytes) capacity *= 2;

        var info = new BufferCreateInfo { SType = StructureType.BufferCreateInfo, Size = capacity, Usage = BufferUsageFlags.VertexBufferBit, SharingMode = SharingMode.Exclusive };
        Check(_vk.CreateBuffer(_device, in info, null, out _vertexBuffers[frame]), "vkCreateBuffer");
        _vk.GetBufferMemoryRequirements(_device, _vertexBuffers[frame], out var req);
        var alloc = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit),
        };
        Check(_vk.AllocateMemory(_device, in alloc, null, out _vertexMemory[frame]), "vkAllocateMemory");
        Check(_vk.BindBufferMemory(_device, _vertexBuffers[frame], _vertexMemory[frame], 0), "vkBindBufferMemory");
        void* mapped;
        Check(_vk.MapMemory(_device, _vertexMemory[frame], 0, capacity, 0, &mapped), "vkMapMemory");
        _vertexMapped[frame] = (nint)mapped;
        _vertexCapacity[frame] = capacity;
    }

    // ------------------------------------------------------------------ per frame

    /// <summary>One frame: opaque and see-through world triangles seen through viewProj, then the overlay in logical window units.</summary>
    public void Draw(Mesh opaque, Mesh transparent, Batch2D overlay, Matrix4x4 viewProj, Vector3 lightDir, Vector3 eye,
        Color4 clear, float logicalW, float logicalH)
    {
        var fb = _window.FramebufferSize;
        if (fb.X <= 0 || fb.Y <= 0) return;

        var fence = _inFlight[_frame];
        _vk.WaitForFences(_device, 1, &fence, true, ulong.MaxValue);

        uint imageIndex = 0;
        var acquire = _khrSwapchain.AcquireNextImage(_device, _swapchain, ulong.MaxValue, _imageAvailable[_frame], default, ref imageIndex);
        if (acquire == Result.ErrorOutOfDateKhr)
        {
            RecreateSwapchain();
            return;
        }
        if (acquire != Result.Success && acquire != Result.SuboptimalKhr)
            throw new InvalidOperationException($"vkAcquireNextImageKHR failed: {acquire}");

        _vk.ResetFences(_device, 1, &fence);

        ulong opaqueBytes = (ulong)opaque.Count * (ulong)sizeof(Vertex3D);
        ulong transBytes = (ulong)transparent.Count * (ulong)sizeof(Vertex3D);
        ulong overlayBytes = (ulong)overlay.Count * (ulong)sizeof(Vertex);
        EnsureVertexCapacity(_frame, opaqueBytes + transBytes + overlayBytes);
        var dst = (byte*)_vertexMapped[_frame];
        fixed (Vertex3D* src = opaque.Vertices) System.Buffer.MemoryCopy(src, dst, (long)opaqueBytes, (long)opaqueBytes);
        fixed (Vertex3D* src = transparent.Vertices) System.Buffer.MemoryCopy(src, dst + opaqueBytes, (long)transBytes, (long)transBytes);
        fixed (Vertex* src = overlay.Vertices) System.Buffer.MemoryCopy(src, dst + opaqueBytes + transBytes, (long)overlayBytes, (long)overlayBytes);

        var push = new MeshPush { ViewProj = viewProj, Light = new Vector4(lightDir, 0), Eye = new Vector4(eye, 1) };
        var cmd = _commandBuffers[_frame];
        Record(cmd, imageIndex, opaque.Count, transparent.Count, overlay.Count, push, clear, logicalW, logicalH);

        var waitSemaphore = _imageAvailable[_frame];
        var signalSemaphore = _renderFinished[imageIndex];
        var waitStage = PipelineStageFlags.ColorAttachmentOutputBit;
        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &waitSemaphore,
            PWaitDstStageMask = &waitStage,
            CommandBufferCount = 1,
            PCommandBuffers = &cmd,
            SignalSemaphoreCount = 1,
            PSignalSemaphores = &signalSemaphore,
        };
        Check(_vk.QueueSubmit(_queue, 1, in submit, fence), "vkQueueSubmit");

        var swapchain = _swapchain;
        var present = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &signalSemaphore,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndex,
        };
        var result = _khrSwapchain.QueuePresent(_queue, in present);

        _frame = (_frame + 1) % FramesInFlight;

        if (result == Result.ErrorOutOfDateKhr || result == Result.SuboptimalKhr || _resized)
            RecreateSwapchain();
        else if (result != Result.Success)
            throw new InvalidOperationException($"vkQueuePresentKHR failed: {result}");
    }

    void Record(CommandBuffer cmd, uint imageIndex, int nOpaque, int nTrans, int nOverlay, MeshPush push, Color4 c, float logicalW, float logicalH)
    {
        Check(_vk.ResetCommandBuffer(cmd, 0), "vkResetCommandBuffer");
        var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
        Check(_vk.BeginCommandBuffer(cmd, in begin), "vkBeginCommandBuffer");

        var clears = stackalloc ClearValue[3];
        clears[0] = new ClearValue { Color = new ClearColorValue { Float32_0 = c.R, Float32_1 = c.G, Float32_2 = c.B, Float32_3 = 1f } };
        clears[1] = new ClearValue { DepthStencil = new ClearDepthStencilValue { Depth = 1f, Stencil = 0 } };
        clears[2] = clears[0];
        var rpBegin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _renderPass,
            Framebuffer = _framebuffers[imageIndex],
            RenderArea = new Rect2D { Offset = new Offset2D { X = 0, Y = 0 }, Extent = _extent },
            ClearValueCount = Msaa ? 3u : 2u,
            PClearValues = clears,
        };
        _vk.CmdBeginRenderPass(cmd, in rpBegin, SubpassContents.Inline);

        var viewport = new Viewport { X = 0, Y = 0, Width = _extent.Width, Height = _extent.Height, MinDepth = 0, MaxDepth = 1 };
        _vk.CmdSetViewport(cmd, 0, 1, in viewport);
        var scissor = new Rect2D { Offset = new Offset2D { X = 0, Y = 0 }, Extent = _extent };
        _vk.CmdSetScissor(cmd, 0, 1, in scissor);

        var buffer = _vertexBuffers[_frame];
        ulong offset = 0;
        if (nOpaque > 0 || nTrans > 0)
        {
            _vk.CmdPushConstants(cmd, _layout3D, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(MeshPush), &push);
            if (nOpaque > 0)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _opaque);
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &buffer, &offset);
                _vk.CmdDraw(cmd, (uint)nOpaque, 1, 0, 0);
            }
            if (nTrans > 0)
            {
                ulong o = (ulong)nOpaque * (ulong)sizeof(Vertex3D);
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _transparent);
                _vk.CmdBindVertexBuffers(cmd, 0, 1, &buffer, &o);
                _vk.CmdDraw(cmd, (uint)nTrans, 1, 0, 0);
            }
        }
        if (nOverlay > 0)
        {
            ulong o = (ulong)(nOpaque + nTrans) * (ulong)sizeof(Vertex3D);
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _overlay);
            _vk.CmdBindVertexBuffers(cmd, 0, 1, &buffer, &o);
            var size = stackalloc float[2] { logicalW, logicalH };
            _vk.CmdPushConstants(cmd, _layout2D, ShaderStageFlags.VertexBit, 0, 8, size);
            _vk.CmdDraw(cmd, (uint)nOverlay, 1, 0, 0);
        }

        _vk.CmdEndRenderPass(cmd);
        Check(_vk.EndCommandBuffer(cmd), "vkEndCommandBuffer");
    }

    public void WaitIdle()
    {
        if (_device.Handle != 0) _vk.DeviceWaitIdle(_device);
    }

    static void Check(Result result, string what)
    {
        if (result != Result.Success) throw new InvalidOperationException($"{what} failed: {result}");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _vk.DeviceWaitIdle(_device);

        DestroySwapchain();
        for (int i = 0; i < FramesInFlight; i++)
        {
            if (_vertexCapacity[i] > 0)
            {
                _vk.UnmapMemory(_device, _vertexMemory[i]);
                _vk.DestroyBuffer(_device, _vertexBuffers[i], null);
                _vk.FreeMemory(_device, _vertexMemory[i], null);
            }
            _vk.DestroySemaphore(_device, _imageAvailable[i], null);
            _vk.DestroyFence(_device, _inFlight[i], null);
        }
        _vk.DestroyCommandPool(_device, _commandPool, null);
        _vk.DestroyPipeline(_device, _opaque, null);
        _vk.DestroyPipeline(_device, _transparent, null);
        _vk.DestroyPipeline(_device, _overlay, null);
        _vk.DestroyPipelineLayout(_device, _layout3D, null);
        _vk.DestroyPipelineLayout(_device, _layout2D, null);
        _vk.DestroyRenderPass(_device, _renderPass, null);
        _vk.DestroyDevice(_device, null);
        _khrSurface.DestroySurface(_instance, _surface, null);
        if (_debugUtils is not null) _debugUtils.DestroyDebugUtilsMessenger(_instance, _messenger, null);
        _vk.DestroyInstance(_instance, null);
        _vk.Dispose();
    }
}
