using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Dms.Services;

/// <summary>
/// تشفير تدفقي للنسخ الاحتياطية: AES-256-GCM على كتل من 1 ميغابايت، والمفتاح مشتق من عبارة التشفير بـ Argon2id.
/// رقم الكتلة وعلامة النهاية ضمن البيانات الموثقة، فيُكشف أي تلف أو اقتطاع أو تبديل.
/// </summary>
public static class Sealed
{
    static readonly byte[] Magic = "DMSBK1"u8.ToArray();
    const int Chunk = 1 << 20;

    static byte[] Key(string pass, byte[] salt)
    {
        using var a = new Argon2id(Encoding.UTF8.GetBytes(pass)) { Salt = salt, MemorySize = 65536, Iterations = 3, DegreeOfParallelism = 2 };
        return a.GetBytes(32);
    }

    static byte[] Aad(long index, bool last)
    {
        var b = new byte[9];
        BinaryPrimitives.WriteInt64BigEndian(b, index);
        b[8] = last ? (byte)1 : (byte)0;
        return b;
    }

    public sealed class Writer : Stream
    {
        readonly Stream _out;
        readonly AesGcm _aes;
        readonly byte[] _buf = new byte[Chunk];
        int _n;
        long _index;
        bool _done;

        public Writer(Stream output, string pass)
        {
            _out = output;
            var salt = RandomNumberGenerator.GetBytes(16);
            output.Write(Magic);
            output.Write(salt);
            _aes = new AesGcm(Key(pass, salt), 16);
        }

        public override void Write(ReadOnlySpan<byte> s)
        {
            while (s.Length > 0)
            {
                if (_n == Chunk) Emit(false);
                var k = Math.Min(s.Length, Chunk - _n);
                s[..k].CopyTo(_buf.AsSpan(_n));
                _n += k;
                s = s[k..];
            }
        }

        void Emit(bool last)
        {
            Span<byte> head = stackalloc byte[5 + 12 + 16];
            BinaryPrimitives.WriteInt32BigEndian(head, _n);
            head[4] = last ? (byte)1 : (byte)0;
            RandomNumberGenerator.Fill(head.Slice(5, 12));
            var cipher = new byte[_n];
            _aes.Encrypt(head.Slice(5, 12), _buf.AsSpan(0, _n), cipher, head[17..], Aad(_index++, last));
            _out.Write(head);
            _out.Write(cipher);
            _n = 0;
        }

        /// <summary>يجب استدعاؤها لإتمام الملف؛ بدونها يُعد الملف مقتطعاً عند القراءة.</summary>
        public void Complete() { if (!_done) { Emit(true); _done = true; } }
        public override void Write(byte[] b, int o, int c) => Write(b.AsSpan(o, c));
        public override void Flush() { }
        protected override void Dispose(bool d) { if (d) _aes.Dispose(); base.Dispose(d); }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
    }

    public sealed class Reader : Stream
    {
        readonly Stream _in;
        readonly AesGcm _aes;
        byte[] _buf = [];
        int _pos;
        long _index;
        bool _last;

        public Reader(Stream input, string pass)
        {
            _in = input;
            var h = new byte[Magic.Length + 16];
            if (input.ReadAtLeast(h, h.Length, false) < h.Length || !h.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new InvalidDataException("الملف ليس نسخة احتياطية صالحة");
            _aes = new AesGcm(Key(pass, h[Magic.Length..]), 16);
        }

        bool Next()
        {
            if (_last) return false;
            var head = new byte[33];
            if (_in.ReadAtLeast(head, 33, false) < 33) throw new InvalidDataException("النسخة الاحتياطية مقتطعة");
            var n = BinaryPrimitives.ReadInt32BigEndian(head);
            if (n is < 0 or > Chunk) throw new InvalidDataException("النسخة الاحتياطية تالفة");
            _last = head[4] == 1;
            var cipher = new byte[n];
            if (_in.ReadAtLeast(cipher, n, false) < n) throw new InvalidDataException("النسخة الاحتياطية مقتطعة");
            _buf = new byte[n];
            try { _aes.Decrypt(head.AsSpan(5, 12), cipher, head.AsSpan(17, 16), _buf, Aad(_index++, _last)); }
            catch (AuthenticationTagMismatchException) { throw new InvalidDataException("عبارة التشفير غير صحيحة أو أن النسخة تالفة"); }
            _pos = 0;
            return true;
        }

        public override int Read(Span<byte> b)
        {
            while (_pos == _buf.Length) if (!Next()) return 0;
            var k = Math.Min(b.Length, _buf.Length - _pos);
            _buf.AsSpan(_pos, k).CopyTo(b);
            _pos += k;
            return k;
        }

        public override int Read(byte[] b, int o, int c) => Read(b.AsSpan(o, c));
        protected override void Dispose(bool d) { if (d) _aes.Dispose(); base.Dispose(d); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}
