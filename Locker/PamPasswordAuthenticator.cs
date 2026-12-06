using System.Runtime.InteropServices;

namespace VoltLck;

internal static class PamPasswordAuthenticator
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PamConversation { public ConversationCallback Callback; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PamMessage { public int Style; public IntPtr Message; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PamResponse { public IntPtr Response; public int ReturnCode; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ConversationCallback(int count, IntPtr messages, out IntPtr responses, IntPtr data);

    [DllImport("libpam.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int pam_start(string service, string user, ref PamConversation conversation, out IntPtr handle);
    [DllImport("libpam.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int pam_authenticate(IntPtr handle, int flags);
    [DllImport("libpam.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int pam_acct_mgmt(IntPtr handle, int flags);
    [DllImport("libpam.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int pam_end(IntPtr handle, int status);
    [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr calloc(nuint count, nuint size);
    [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr strdup(string value);
    [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
    private static extern void free(IntPtr memory);

    public static bool Verify(string user, string password)
    {
        if (!OperatingSystem.IsLinux()) return false;
        ConversationCallback callback = (int count, IntPtr messages, out IntPtr responses, IntPtr _) =>
        {
            responses = IntPtr.Zero;
            if (count <= 0 || count > 32) return 19;
            var size = Marshal.SizeOf<PamResponse>();
            var allocated = calloc((nuint)count, (nuint)size);
            if (allocated == IntPtr.Zero) return 5;
            for (var i = 0; i < count; i++)
            {
                var messagePtr = Marshal.ReadIntPtr(messages, i * IntPtr.Size);
                var message = Marshal.PtrToStructure<PamMessage>(messagePtr);
                if (message.Style is 1 or 2)
                {
                    var response = new PamResponse { Response = strdup(password), ReturnCode = 0 };
                    if (response.Response == IntPtr.Zero)
                    {
                        for (var j = 0; j < i; j++) free(Marshal.PtrToStructure<PamResponse>(allocated + j * size).Response);
                        free(allocated);
                        return 5;
                    }
                    Marshal.StructureToPtr(response, allocated + i * size, false);
                }
            }
            responses = allocated;
            return 0;
        };
        var conversation = new PamConversation { Callback = callback };
        IntPtr handle = IntPtr.Zero;
        try
        {
            var result = pam_start("login", user, ref conversation, out handle);
            if (result == 0) result = pam_authenticate(handle, 0);
            if (result == 0) result = pam_acct_mgmt(handle, 0);
            return result == 0;
        }
        catch (DllNotFoundException) { return false; }
        finally
        {
            if (handle != IntPtr.Zero) pam_end(handle, 0);
            GC.KeepAlive(callback);
        }
    }
}
