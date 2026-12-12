using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Principal;

namespace MrController
{
    internal static class UsbHelperProgram
    {
        private static readonly string LeaseFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CorrigeGatilhos", "hid-hide.json");

        private static int Main(string[] args)
        {
            Guid token;
            if (args.Length != 1 || !Guid.TryParseExact(args[0], "N", out token))
                return 13;

            try
            {
                using (var reply = new NamedPipeClientStream(".", "mrController.Usb." + token.ToString("N"),
                    PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification))
                {
                    reply.Connect(4000);
                    Lease lease = ReadLease();
                    int result = lease != null && lease.Token == token && lease.DevicePaths != null && lease.DevicePaths.Length > 0
                        ? UsbPort.Cycle(lease.DevicePaths[0], () => OwnsPort(token, lease.DevicePaths[0]))
                        : 13;
                    using (var writer = new BinaryWriter(reply))
                        writer.Write(result);
                    return result;
                }
            }
            catch { return 1; }
        }

        private static bool OwnsPort(Guid token, string instance)
        {
            Lease current = ReadLease();
            return current != null && current.Token == token && current.DevicePaths != null && current.DevicePaths.Length > 0 &&
                StringComparer.OrdinalIgnoreCase.Equals(current.DevicePaths[0], instance);
        }

        private static Lease ReadLease()
        {
            using (var stream = File.OpenRead(LeaseFile))
            {
                if (stream.Length > 65536)
                    return null;
                return (Lease)new DataContractJsonSerializer(typeof(Lease)).ReadObject(stream);
            }
        }

        [DataContract]
        private sealed class Lease
        {
            [DataMember] public Guid Token { get; set; }
            [DataMember] public string[] DevicePaths { get; set; }
        }
    }
}
