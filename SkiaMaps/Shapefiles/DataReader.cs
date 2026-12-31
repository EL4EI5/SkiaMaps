using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SkiaMaps.Shapefiles
{
    /// <summary>In-memory dBase (.dbf) attribute table. Immutable after load.</summary>
    public sealed class ShapefileData
    {
        private readonly string[,] _rawData;
        private readonly Dictionary<string, int> _columnIndex;

        public int Records { get; }
        public bool IsEmpty { get; }
        public string[] Columns { get; }
        public char[] FieldTypes { get; }

        public static ShapefileData Empty { get; } = new ShapefileData();

        public ShapefileData()
        {
            _rawData = new string[0, 0];
            Columns = Array.Empty<string>();
            FieldTypes = Array.Empty<char>();
            _columnIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            IsEmpty = true;
        }

        public ShapefileData(string[,] data, string[] columns, char[] fieldTypes, int records)
        {
            _rawData = data;
            Columns = columns;
            FieldTypes = fieldTypes;
            Records = records;
            _columnIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < columns.Length; i++)
                _columnIndex.TryAdd(columns[i], i);
            IsEmpty = records <= 0 || columns.Length == 0;
        }

        public string this[int record, int column]
        {
            get
            {
                if (IsEmpty) return null;
                if (record < 0 || record >= Records || column < 0 || column >= Columns.Length) return null;
                return _rawData[record, column];
            }
        }

        /// <summary>Case-insensitive column lookup. Returns -1 when not found.</summary>
        public int IndexOf(string columnName)
        {
            if (IsEmpty || string.IsNullOrWhiteSpace(columnName)) return -1;
            return _columnIndex.TryGetValue(columnName.Trim(), out var index) ? index : -1;
        }

        public string GetValue(int record, int column)
        {
            if (IsEmpty || column < 0 || record < 0 || record >= Records) return null;
            return _rawData[record, column];
        }
    }

    internal static class DataReader
    {
        public static ShapefileData ReadFile(string fileName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(fileName) || !File.Exists(fileName))
                    return ShapefileData.Empty;

                using var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 15);
                using var reader = new BinaryReader(stream);

                if (stream.Length < 33) return ShapefileData.Empty;

                byte version = reader.ReadByte();
                // 0x03 = standard dBase III without memo; 0x83 = with memo. Both share the same header layout.
                if ((version & 0x07) != 0x03) return ShapefileData.Empty;

                stream.Position = 4;
                int records = reader.ReadInt32();
                short headerLength = reader.ReadInt16();
                short recordLength = reader.ReadInt16();

                if (records <= 0 || headerLength < 33 || recordLength <= 0) return ShapefileData.Empty;

                long dataBytes = stream.Length - headerLength;
                if (dataBytes < recordLength) return ShapefileData.Empty;
                records = (int)Math.Min(records, dataBytes / recordLength);
                if (records <= 0) return ShapefileData.Empty;

                int fieldCount = (headerLength - 33) / 32;
                // Some writers do not count the terminator byte, so make room for one extra field and stop on the 0x0D terminator.
                var names = new List<string>(fieldCount + 1);
                var types = new List<char>(fieldCount + 1);
                var lengths = new List<int>(fieldCount + 1);

                for (int i = 0; i < fieldCount; i++)
                {
                    stream.Position = 32 + i * 32;
                    if (stream.Position + 32 > stream.Length) break;
                    // A 0x0D byte marks the end of the field descriptor array.
                    if (reader.ReadByte() == 0x0D) break;
                    stream.Position = 32 + i * 32;

                    var nameBytes = reader.ReadBytes(11);
                    string name = Encoding.UTF8.GetString(nameBytes).TrimEnd('\0').Trim();
                    char fieldType = (char)reader.ReadByte();
                    reader.ReadBytes(4); // field data address (unused)
                    int length = reader.ReadByte();
                    reader.ReadByte();   // decimal count
                    reader.ReadBytes(14); // reserved

                    if (string.IsNullOrEmpty(name)) continue;

                    names.Add(name);
                    types.Add(fieldType);
                    lengths.Add(length);
                }

                int fields = names.Count;
                if (fields == 0) return ShapefileData.Empty;

                // Make sure the row size described by the header fits our fields.
                int rowBytes = 1;
                for (int c = 0; c < fields; c++) rowBytes += lengths[c];
                int usableRecordLength = Math.Max(recordLength, rowBytes);

                var data = new string[records, fields];
                var rowBuffer = new byte[Math.Max(rowBytes, usableRecordLength)];

                for (int r = 0; r < records; r++)
                {
                    long rowPos = headerLength + (long)r * recordLength;
                    if (rowPos + usableRecordLength > stream.Length) break;
                    stream.Position = rowPos;

                    int read = 0;
                    while (read < usableRecordLength)
                    {
                        int n = stream.Read(rowBuffer, read, usableRecordLength - read);
                        if (n <= 0) break;
                        read += n;
                    }

                    if (read <= 0) break;
                    bool deleted = rowBuffer[0] == (byte)'*';
                    int offset = 1;

                    for (int c = 0; c < fields; c++)
                    {
                        int len = lengths[c];
                        if (offset + len > read) { data[r, c] = string.Empty; continue; }

                        string value;
                        if (deleted)
                        {
                            value = string.Empty;
                        }
                        else if (types[c] == 'L')
                        {
                            byte b = rowBuffer[offset];
                            value = (b == (byte)'T' || b == (byte)'t') ? "true" : (b == (byte)'Y' || b == (byte)'y') ? "true" : "false";
                        }
                        else
                        {
                            value = Encoding.UTF8.GetString(rowBuffer, offset, len).Trim('\0', ' ');
                        }

                        data[r, c] = value;
                        offset += len;
                    }
                }

                return new ShapefileData(data, names.ToArray(), types.ToArray(), records);
            }
            catch
            {
                return ShapefileData.Empty;
            }
        }
    }
}
