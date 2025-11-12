using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;

class Program
{
    static void Main()
    {
        var sensor = new SensorClient("192.168.10.86", 8899, "01");

        if (!sensor.Connect())
        {
            Console.WriteLine("[ERROR] 연결 실패");
            return;
        }

        Console.WriteLine("[INFO] 30초마다 온도/습도 조회 시작... (Ctrl+C로 종료)");

        while (true)
        {
            try
            {
                var humidity = sensor.RequestData("HP0");
                var temperature = sensor.RequestData("TP0");

                Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] 온도={temperature.Value:0.0}°C, 습도={humidity.Value:0.0}%Rh");

                Thread.Sleep(30000); // 30초 대기
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERROR] {ex.Message}");
            }
        }
    }
}

/// <summary>
/// CNT-1SHR-1 전용 센서 통신 모듈 (TCP BCC ASCII 프로토콜)
/// </summary>
class SensorClient : IDisposable
{
    private readonly string ip;
    private readonly int port;
    private readonly string deviceId;
    private TcpClient? client;
    private NetworkStream? stream;

    public SensorClient(string ip, int port, string deviceId)
    {
        this.ip = ip;
        this.port = port;
        this.deviceId = deviceId;
    }

    public bool Connect()
    {
        try
        {
            client = new TcpClient();
            client.Connect(ip, port);
            stream = client.GetStream();
            stream.ReadTimeout = 5000;
            stream.WriteTimeout = 5000;
            Console.WriteLine($"[CONNECT] {ip}:{port} (ID={deviceId}) 연결됨");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] Connect(): {ex.Message}");
            return false;
        }
    }

    public (double Value, int DecimalPoint, char Error, char Output) RequestData(string command)
    {
        if (stream == null || !client!.Connected)
            throw new InvalidOperationException("TCP 연결되지 않음");

        byte[] req = BuildBccRequest(deviceId, command);
        stream.Write(req, 0, req.Length);
        Thread.Sleep(150);

        byte[] resp = ReadBccResponse(stream);
        if (resp.Length == 0)
            throw new Exception("응답 없음");

        if (!CheckBCC(resp))
            throw new Exception("BCC 불일치");

        var dataBytes = resp.Skip(8).Take(7).ToArray();
        Console.WriteLine($"[{command}] RECV HEX = {Hex(dataBytes)}");

        return ParseData(command, dataBytes);
    }

    private (double, int, char, char) ParseData(string command, byte[] dataBytes)
    {
        if (dataBytes.Length < 7)
            throw new Exception("데이터 길이 부족");

        string hexStr = Encoding.ASCII.GetString(dataBytes.Take(4).ToArray());
        if (!int.TryParse(hexStr, System.Globalization.NumberStyles.HexNumber, null, out int rawValue))
            rawValue = 0;

        int p = dataBytes[4] - 0x30;
        if (p < 0 || p > 3) p = 0;

        double value = rawValue / Math.Pow(10, p);

        char err = (char)dataBytes[5];
        char outp = (char)dataBytes[6];

        string unit = command.StartsWith("T") ? "°C" : "%Rh";
        Console.WriteLine($"[{command}] = {value:0.###} {unit} (p={p}, err={err}, out={outp})");

        return (value, p, err, outp);
    }

    private static byte[] BuildBccRequest(string asciiId, string command)
    {
        var list = new List<byte>();
        list.Add(0x02);
        list.AddRange(Encoding.ASCII.GetBytes(asciiId));
        list.AddRange(Encoding.ASCII.GetBytes("RX"));
        list.AddRange(Encoding.ASCII.GetBytes(command));
        list.Add(0x03);

        byte[] frame = list.ToArray();
        byte bcc = CalculateBCC(frame, frame.Length);
        return frame.Concat(new[] { bcc }).ToArray();
    }

    private static byte[] ReadBccResponse(NetworkStream stream)
    {
        var list = new List<byte>();
        int b;
        stream.ReadTimeout = 3000;

        while ((b = stream.ReadByte()) != 0x02)
        {
            if (b == -1) return new byte[0];
        }
        list.Add((byte)b);

        while ((b = stream.ReadByte()) != 0x03)
        {
            if (b == -1) return new byte[0];
            list.Add((byte)b);
        }
        list.Add((byte)b);

        b = stream.ReadByte(); // BCC
        if (b != -1) list.Add((byte)b);

        return list.ToArray();
    }

    private static byte CalculateBCC(byte[] data, int length)
    {
        byte bcc = 0;
        for (int i = 0; i < length; i++)
            bcc ^= data[i];
        return bcc;
    }

    private static bool CheckBCC(byte[] frame)
    {
        if (frame.Length < 3) return false;
        byte recv = frame[^1];
        byte calc = CalculateBCC(frame, frame.Length - 1);
        return recv == calc;
    }

    private static string Hex(byte[] buf) => string.Join(" ", buf.Select(b => b.ToString("X2")));

    public void Dispose()
    {
        stream?.Dispose();
        client?.Close();
    }
}
