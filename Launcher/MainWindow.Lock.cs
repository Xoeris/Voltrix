using System.Net.Sockets;
using System.Text;
using Avalonia.Interactivity;

namespace VoltDsk;

public partial class MainWindow
{
    private void LockButton_Click(object? sender, RoutedEventArgs e)
    {
        var path = Environment.GetEnvironmentVariable("VOLTRIX_LOCK_SOCKET");
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(path));
            socket.Send(Encoding.ASCII.GetBytes("lock"));
        }
        catch (SocketException) { }
    }
}
