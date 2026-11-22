#:package DiscUtils.Ntfs@0.16.13
#:package DiscUtils.Vhd@0.16.13

using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Text;
using DiscUtils;
using DiscUtils.Ntfs;
using DiscUtils.Partitions;
using DiscUtils.Streams;
using DiscUtils.Vhd;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("This fixture targets native Windows NTFS.");

if (args is not [string output] || !Path.IsPathFullyQualified(output) ||
    !Path.GetExtension(output).Equals(".vhd", StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Specify a new absolute .vhd path.");

const long capacity = 128 * 1024 * 1024;
const string label = "TV80-SYNTH";
const string workspace = "synthetic-workspace";
const string workspaceAcl = "O:BAG:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1301bf;;;AU)";
const string markerName = "TELEVAULT_80_FIXTURE.txt";
const string markerText = "TeleVault #80 disposable Windows storage fixture\n";

using (var image = new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
{
    using (var disk = Disk.InitializeDynamic(image, Ownership.None, capacity))
    {
        BiosPartitionTable.Initialize(disk, WellKnownPartitionType.WindowsNtfs);
        var volume = new VolumeManager(disk).GetLogicalVolumes().Single();
        using var formatted = NtfsFileSystem.Format(volume, label, new NtfsFormatOptions());
        formatted.CreateDirectory(workspace);
        formatted.SetSecurity(workspace, new RawSecurityDescriptor(workspaceAcl));
        using var marker = formatted.OpenFile(markerName, FileMode.CreateNew, FileAccess.Write);
        marker.Write(Encoding.UTF8.GetBytes(markerText));
    }

    image.Flush(flushToDisk: true);
}

using (var disk = new Disk(output, FileAccess.Read))
{
    var volume = new VolumeManager(disk).GetLogicalVolumes().Single();
    using var content = volume.Open();
    using var ntfs = new NtfsFileSystem(content);
    using var marker = ntfs.OpenFile(markerName, FileMode.Open, FileAccess.Read);
    using var reader = new StreamReader(marker, Encoding.UTF8);
    if (disk.Capacity != capacity || ntfs.VolumeLabel != label || reader.ReadToEnd() != markerText ||
        !ntfs.DirectoryExists(workspace) || ntfs.GetSecurity(workspace).DiscretionaryAcl.Count != 3)
        throw new InvalidDataException("The detached fixture failed read-back validation.");

    Console.WriteLine($"Detached NTFS partition {ntfs.VolumeLabel}, capacity {disk.Capacity}, free {ntfs.AvailableSpace}.");
}
using var result = File.OpenRead(output);
Console.WriteLine($"VHD file size {result.Length}, SHA-256 {Convert.ToHexStringLower(SHA256.HashData(result))}.");
