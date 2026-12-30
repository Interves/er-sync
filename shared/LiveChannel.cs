using System.Net.Sockets;
using System.Net.Security;

namespace Berry;

// The TLS handshake authenticates a distinct operation. Idle traffic is one
// byte per signal. A start/ack barrier gives the existing protocol exclusive
// use of the stream for the whole round, including any file payload.
internal static class LiveChannel
{
    internal const byte Full=1, Fast=2, Signal=3, Ack=4;

    internal static async Task Serve(Stream stream, Engine engine, string device,
        Action<byte> round, Action abort)
    {
        var gate = new object();
        bool busy=false, pending=false, announced=false, stopped=false;
        void Announce()
        {
            if (announced || stopped) return;
            announced=true;
            stream.WriteByte(Signal);
            stream.Flush();
        }
        void Wake(string id)
        {
            if (id!=device) return;
            try
            {
                lock(gate)
                {
                    if (busy) pending=true;
                    else Announce();
                }
            }
            catch(Exception) { abort(); }
        }
        engine.Ready+=Wake;
        try
        {
            var command=new byte[1];
            while(true)
            {
                using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40)))
                using(var registration=timeout.Token.Register(abort))
                {
                    if(await stream.ReadAsync(command,0,1).ConfigureAwait(false)==0) return;
                }
                if(command[0]!=Fast && command[0]!=Full) throw new InvalidDataException("未知传输请求");
                lock(gate)
                {
                    busy=true;
                    announced=false;
                    stream.WriteByte(Ack);
                    stream.Flush();
                }
                round(command[0]);
                lock(gate)
                {
                    busy=false;
                    if(pending) { pending=false; Announce(); }
                }
            }
        }
        finally
        {
            engine.Ready-=Wake;
            lock(gate) stopped=true;
        }
    }

    internal sealed class Client : IDisposable
    {
        readonly TcpClient tcp;
        readonly SslStream tls;
        readonly Action wake;
        Task ack;
        int closed;
        internal bool Closed => Volatile.Read(ref closed)!=0;

        internal Client(TcpClient tcp, SslStream tls, Action wake)
        {
            this.tcp=tcp;
            this.tls=tls;
            this.wake=wake;
            ack=ReadAck();
        }

        // Only one reader at a time. While idle it can receive a peer's
        // signal; after the ack it yields to the synchronous exchange.
        async Task ReadAck()
        {
            try
            {
                var marker=new byte[1];
                while(await tls.ReadAsync(marker,0,1).ConfigureAwait(false)==1)
                {
                    if(marker[0]==Ack) return;
                    if(marker[0]!=Signal) break;
                    if(!Closed) wake();
                }
            }
            catch(Exception) { }
            Dispose();
        }

        internal void Run(byte command,Action<Stream> round)
        {
            if(Closed) throw new IOException("连接已中断");
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4)))
            using(var registration=timeout.Token.Register(()=>BerryLan.Abort(tcp)))
            {
                tls.WriteByte(command);
                tls.Flush();
                ack.GetAwaiter().GetResult();
                if(Closed || timeout.IsCancellationRequested) throw new IOException("设备未响应");
            }
            round(tls);
            ack=ReadAck();
        }

        public void Dispose()
        {
            if(Interlocked.Exchange(ref closed,1)!=0) return;
            BerryLan.Abort(tcp);
            tls.Dispose();
            tcp.Dispose();
        }
    }
}
