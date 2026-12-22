// Temporary vendored copy of AwAUI.Desktop.Linux's LinuxDesktopBackend (upstream
// src/AwAUI.Desktop.Linux/LinuxDesktopBackend.cs at v0.3.6), minus the diagnostics log
// hooks. AwAUI.Desktop.Linux 0.3.6 never landed on nuget.org (the publish workflow ran
// green but the package is absent while every sibling is indexed), so the AppHost
// references the metapackage's parts (AwAUI.Desktop + X11 + Wayland + Rhi.Gles +
// Rhi.Vulkan) directly and registers the backend here. Drop this file and go back to
// the metapackage once AwAUI.Desktop.Linux 0.3.6 is on NuGet.
using System;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;

namespace StudyBible.AppHost;

internal static class LinuxDesktopBackend
{
#pragma warning disable CA2255 // module initializer is how the upstream package registers the backend too
    [System.Runtime.CompilerServices.ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize() => Register();

    internal static void Register()
    {
        if (!OperatingSystem.IsLinux()) return;

        bool preferWayland = ShouldPreferWayland();
        AwAUI.Desktop.DesktopPlatform.Register(
            "Linux",
            preferWayland ? "AwAUI.Wayland" : "AwAUI.X11",
            static () => CreateLinuxPlatform(),
            static preferGpu => CreateRenderBackend(AwAUI.Desktop.DesktopPlatform.IsGpuRendererEnabled && preferGpu));
    }

    private static RenderBackend CreateRenderBackend(bool useGpu)
    {
        if (!useGpu)
            return new SoftwareRenderBackend();
        if (string.Equals(Environment.GetEnvironmentVariable(AwAUI.Rhi.Vulkan.VulkanRenderer.EnvironmentVariable)?.Trim(), "vulkan", StringComparison.OrdinalIgnoreCase))
            return AwAUI.Rhi.Vulkan.VulkanRenderer.CreateDeferred();
        return AwAUI.Rhi.Gles.GlesRenderer.CreateDeferred();
    }

    private static bool ShouldPreferWayland()
    {
        string? explicitBackend = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
        if (string.Equals(explicitBackend, "x11", StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.Equals(explicitBackend, "wayland", StringComparison.OrdinalIgnoreCase))
            return true;
        return AwAUI.Wayland.WaylandPlatform.IsAvailable();
    }

    private static PlatformBackend CreateLinuxPlatform()
    {
        string? explicitBackend = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
        if (string.Equals(explicitBackend, "x11", StringComparison.OrdinalIgnoreCase))
            return new AwAUI.X11.X11Platform();
        if (string.Equals(explicitBackend, "wayland", StringComparison.OrdinalIgnoreCase))
            return new AwAUI.Wayland.WaylandPlatform();

        if (AwAUI.Wayland.WaylandPlatform.IsAvailable())
        {
            try
            {
                var wayland = new AwAUI.Wayland.WaylandPlatform();
                // GNOME/Mutter has no server-side decorations; with XWayland around the
                // upstream policy is X11 for a native titlebar, same as the metapackage.
                if (!wayland.SupportsServerSideDecorations && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
                {
                    try
                    {
                        var x11 = new AwAUI.X11.X11Platform();
                        wayland.Dispose();
                        return x11;
                    }
                    catch (PlatformNotSupportedException)
                    {
                        return wayland;
                    }
                }
                return wayland;
            }
            catch (PlatformNotSupportedException)
            {
                // fall through to X11
            }
        }

        return new AwAUI.X11.X11Platform();
    }
}
