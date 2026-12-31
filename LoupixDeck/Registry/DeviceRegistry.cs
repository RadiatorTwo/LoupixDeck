using System.Text;
using LoupixDeck.LoupedeckDevice.Device;

namespace LoupixDeck.Registry;

public static class DeviceRegistry
{
    /// <param name="Geometry">
    /// Pixel geometry of this model. Carried on the registry entry — not read from a live
    /// <see cref="LoupixDeck.LoupedeckDevice.Device.LoupedeckDevice"/> — because services are
    /// built before the device object exists (and it never appears at all without hardware).
    /// </param>
    /// <param name="Baudrate">
    /// Serial rate this model is opened at. Carried here rather than inside the device class
    /// so the connection rate is resolved before the device object exists — the same reason
    /// <paramref name="Geometry"/> lives on the entry. Defaults to
    /// <see cref="LoupixDeck.LoupedeckDevice.Constants.DefaultBaudrate"/>; a model that needs
    /// a different rate states it on its own entry.
    /// </param>
    /// <param name="HasWheel">
    /// True for a model with a centre wheel and the extra round buttons around it (Loupedeck CT).
    /// Two models with the same <paramref name="Geometry"/> share the upper part only when this differs.
    /// </param>
    /// <param name="IsHid">
    /// True for a model that is a USB HID device and not a serial one. It has no port and no
    /// baud rate: it is found in the system's HID list (see <see cref="Utils.HidDeviceScan"/>)
    /// and named by <see cref="Utils.HidPort"/>.
    /// </param>
    public record DeviceInfo(
        string Name,
        string VendorId,
        string ProductId,
        Type DeviceType,
        DeviceGeometry Geometry,
        int Baudrate = LoupixDeck.LoupedeckDevice.Constants.DefaultBaudrate,
        bool HasWheel = false,
        bool IsHid = false)
    {
        /// <summary>
        /// Filesystem-safe slug derived from the device name. Used to scope the
        /// per-device config file (e.g. "loupedeck-live-s" → config_loupedeck-live-s.json).
        /// </summary>
        public string Slug => Slugify(Name);

        /// <summary>True for a deck in the local network. It has neither a USB identity nor a port, and
        /// <see cref="Services.RemoteDeck.RemoteDeckLinks"/> tells when it is there.</summary>
        public bool IsRemote => DeviceType == typeof(RemoteDeckDevice);
    }

    public static readonly List<DeviceInfo> SupportedDevices =
    [
        new("Loupedeck Live", "2ec2", "0004", typeof(LoupedeckLiveDevice), RazerStreamControllerDevice.KnownGeometry),
        new("Loupedeck Live S", "2ec2", "0006", typeof(LoupedeckLiveSDevice), LoupedeckLiveSDevice.KnownGeometry),
        new("Razer Stream Controller", "1532", "0d06", typeof(RazerStreamControllerDevice), RazerStreamControllerDevice.KnownGeometry),
        new("Razer Stream Controller X", "1532", "0d09", typeof(RazerStreamControllerXDevice), RazerStreamControllerXDevice.KnownGeometry),
        new("Loupedeck CT", "2ec2", "0003", typeof(LoupedeckCtDevice), LoupedeckCtDevice.KnownGeometry, HasWheel: true),
        new("Loupedeck CT", "2ec2", "0007", typeof(LoupedeckCtDevice), LoupedeckCtDevice.KnownGeometry, HasWheel: true),
        // A USB HID device, not a serial one. Runs under Windows; not verified on Linux or macOS.
        new("MX Creative Keypad", "046d", "c354", typeof(MxCreativeKeypadDevice), MxCreativeKeypadDevice.KnownGeometry,
            IsHid: true),
        // No USB ids, so a scan never finds it. They only have to lead back to this entry.
        new("Remote Deck", "remote", "deck", typeof(RemoteDeckDevice), RemoteDeckDevice.KnownGeometry)
    ];

    public static DeviceInfo GetDeviceByVidPid(string vid, string pid)
    {
        if (string.IsNullOrEmpty(vid) || string.IsNullOrEmpty(pid)) return null;
        return SupportedDevices.FirstOrDefault(d =>
            string.Equals(d.VendorId, vid, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(d.ProductId, pid, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// How well content made on the model <paramref name="madeForSlug"/> fits <paramref name="device"/>.
    /// Models with the same keys, dials and strips share content: the Loupedeck Live and the
    /// Razer Stream Controller are the same hardware under two names. The Loupedeck CT has the
    /// same upper part plus a wheel and extra buttons: CT content fits a model without them
    /// fully (it has nothing to put there), while other content leaves them empty on a CT.
    /// </summary>
    public static DeviceFit FitOf(string madeForSlug, DeviceInfo device)
    {
        if (string.IsNullOrEmpty(madeForSlug) || device is null)
            return DeviceFit.None;

        if (string.Equals(madeForSlug, device.Slug, StringComparison.OrdinalIgnoreCase))
            return DeviceFit.Exact;

        DeviceInfo madeFor = SupportedDevices.FirstOrDefault(d =>
            string.Equals(d.Slug, madeForSlug, StringComparison.OrdinalIgnoreCase));
        if (madeFor is null || madeFor.Geometry != device.Geometry)
            return DeviceFit.None;

        return madeFor.HasWheel || !device.HasWheel ? DeviceFit.Exact : DeviceFit.Partial;
    }

    private static string Slugify(string name)
    {
        var sb = new StringBuilder(name.Length);
        var lastDash = false;
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        if (lastDash) sb.Length--;
        return sb.ToString();
    }
}
