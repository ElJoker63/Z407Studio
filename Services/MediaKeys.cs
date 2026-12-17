using System.Runtime.InteropServices;
using System.Threading;

namespace Z407Control.Services;

/// <summary>Teclas multimedia de Windows para controlar el reproductor activo del PC.</summary>
public static class MediaKeys
{
    private const byte VkMediaNextTrack = 0xB0;
    private const byte VkMediaPrevTrack = 0xB1;
    private const byte VkMediaPlayPause = 0xB3;
    private const uint KeyEventKeyUp = 0x0002;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, System.UIntPtr dwExtraInfo);

    public static void NextTrack() => Press(VkMediaNextTrack);
    public static void PrevTrack() => Press(VkMediaPrevTrack);
    public static void PlayPause() => Press(VkMediaPlayPause);

    private static void Press(byte vk)
    {
        keybd_event(vk, 0, 0, System.UIntPtr.Zero);
        Thread.Sleep(18);
        keybd_event(vk, 0, KeyEventKeyUp, System.UIntPtr.Zero);
    }
}
