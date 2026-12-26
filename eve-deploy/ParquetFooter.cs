using System.Text;

namespace maas.DeployFromGitHub;

// What a Parquet file says of itself in its footer: its row count and top-level column names, read on this computer so the count owes nothing
// to Data Explorer. The footer is Thrift's compact form, of which only the two fields and the skipping of the rest are needed.
public sealed record ParquetFooter(long Rows, IReadOnlyList<string> Columns)
{
    private static readonly byte[] Magic = "PAR1"u8.ToArray();

    public static ParquetFooter Read(Stream file)
    {
        byte[] tail = new byte[8];
        if (file.Length < 12)
            throw new InvalidDataException("It is not a whole Parquet file.");
        file.Seek(-8, SeekOrigin.End);
        file.ReadExactly(tail);
        int length = BitConverter.ToInt32(tail, 0);
        if (!tail.AsSpan(4).SequenceEqual(Magic) || length <= 0 || length > file.Length - 12 || length > 64 << 20)
            throw new InvalidDataException("It is not a whole Parquet file.");
        byte[] footer = new byte[length];
        file.Seek(-8 - length, SeekOrigin.End);
        file.ReadExactly(footer);
        try { return Parse(footer); }
        catch (Exception exception) when (exception is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Its footer cannot be read.");
        }
    }

    private static ParquetFooter Parse(byte[] footer)
    {
        var reader = new Thrift(footer);
        long? rows = null;
        var elements = new List<(string Name, int Children)>();
        for (short field = 0; reader.NextField(ref field, out int type);)
        {
            if (field == 2 && type == Thrift.List)
            {
                int count = reader.ListHeader(out _);
                for (int element = 0; element < count; element++)
                    elements.Add(Element(reader));
            }
            else if (field == 3 && type == Thrift.Long)
                rows = reader.Number();
            else
                reader.Skip(type);
        }
        if (rows is not { } counted || counted < 0 || elements.Count == 0)
            throw new InvalidDataException("Its footer gives no row count or no columns.");

        // The schema is a flattened tree, the root first; a top-level column's own children are passed over.
        var columns = new List<string>();
        int at = 1;
        for (int column = 0; column < elements[0].Children; column++)
        {
            columns.Add(elements[at].Name);
            for (int left = 1; left > 0; left--)
                left += elements[at++].Children;
        }
        return new ParquetFooter(counted, columns);
    }

    private static (string Name, int Children) Element(Thrift reader)
    {
        string name = "";
        int children = 0;
        for (short field = 0; reader.NextField(ref field, out int type);)
        {
            if (field == 4 && type == Thrift.Binary)
                name = reader.Text();
            else if (field == 5 && type == Thrift.Integer)
                children = checked((int)reader.Number());
            else
                reader.Skip(type);
        }
        return (name, children);
    }

    private sealed class Thrift(byte[] bytes)
    {
        public const int Integer = 5, Long = 6, Binary = 8, List = 9;
        private int _at;
        private int _depth;

        private byte Next() => bytes[_at++];

        private ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                byte read = Next();
                value |= (ulong)(read & 0x7f) << shift;
                if (read < 0x80)
                    return value;
            }
            throw new InvalidDataException("Its footer holds a number that does not end.");
        }

        // Zigzag, as the compact form writes every signed whole number.
        public long Number()
        {
            ulong value = Varint();
            return (long)(value >> 1) ^ -(long)(value & 1);
        }

        public string Text()
        {
            int length = checked((int)Varint());
            string text = Encoding.UTF8.GetString(bytes, _at, length);
            _at += length;
            return text;
        }

        public bool NextField(ref short field, out int type)
        {
            byte header = Next();
            type = header & 0x0f;
            if (header == 0)
                return false;
            int delta = header >> 4;
            field = delta == 0 ? checked((short)Number()) : (short)(field + delta);
            return true;
        }

        public int ListHeader(out int type)
        {
            byte header = Next();
            type = header & 0x0f;
            int count = header >> 4;
            count = count == 15 ? checked((int)Varint()) : count;
            // Every element takes a byte at least, so a longer list than the footer is a damaged one.
            return count >= 0 && count <= bytes.Length ? count : throw new InvalidDataException("Its footer holds a list longer than itself.");
        }

        public void Skip(int type, bool inList = false)
        {
            if (++_depth > 32)
                throw new InvalidDataException("Its footer is nested too deep.");
            switch (type)
            {
                case 1 or 2: if (inList) _at++; break;
                case 3: _at++; break;
                case 4 or Integer or Long: Varint(); break;
                case 7: _at += 8; break;
                case Binary: Text(); break;
                case List or 10:
                    for (int count = ListHeader(out int item), each = 0; each < count; each++)
                        Skip(item, true);
                    break;
                case 11:
                    int pairs = checked((int)Varint());
                    if (pairs == 0)
                        break;
                    byte kinds = Next();
                    for (int pair = 0; pair < pairs; pair++)
                    {
                        Skip(kinds >> 4, true);
                        Skip(kinds & 0x0f, true);
                    }
                    break;
                case 12:
                    for (short field = 0; NextField(ref field, out int inner);)
                        Skip(inner);
                    break;
                default: throw new InvalidDataException("Its footer holds a kind of value that is not known.");
            }
            _depth--;
        }
    }
}
