using System;
using System.IO;
using QQBot.Protocol.Messaging;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Sync
{
    public static class GroupDirectory
    {
        public static byte[] Request(ulong code, string folder, uint index, byte[]? context)
        {
            var req = new PbWriter();
            req.Bytes(2, list =>
            {
                list.Uint(1, code);
                list.Uint(2, 3);
                list.String(3, folder);
                list.Uint(5, 60);
                list.Uint(7, 0);
                list.Uint(8, 3);
                list.Uint(9, 1);
                list.Uint(10, 0);
                list.Uint(11, 0);
                list.Uint(13, index);
                list.Bytes(14, context ?? new byte[0]);
            });
            return req.ToArray();
        }

        public static string? StorageText(byte[]? response, uint field)
        {
            var part = PbReader.GetBytes(response, field);
            if (part == null || PbReader.GetUint(part, 1) != 0) return null;
            ulong total = PbReader.GetUint(part, field == 4 ? 4u : 6u);
            ulong used = PbReader.GetUint(part, field == 4 ? 5u : 4u);
            if (total == 0 || total > long.MaxValue || used > long.MaxValue) return null;
            return field == 4 ? "已用 " + TimeFormat.Size((long)used) + " / " + TimeFormat.Size((long)total)
                : used + " / " + total + " 个文件";
        }

        public static ProtocolGroupFilePage Parse(byte[]? response, uint index)
        {
            var data = PbReader.GetBytes(response, 2);
            if (data == null) throw new InvalidDataException("未收到群文件列表");
            if (PbReader.GetUint(data, 1) != 0)
            {
                var reason = PbReader.GetString(data, 3);
                throw new InvalidOperationException(string.IsNullOrEmpty(reason) ? "无法读取目录" : reason);
            }

            var page = new ProtocolGroupFilePage();
            var reader = new PbReader(data);
            PbField entry;
            while (reader.Next(out entry))
            {
                if (entry.Tag != 5 || entry.WireType != 2) continue;
                var folder = PbReader.GetBytes(entry.BytesValue, 2);
                var file = PbReader.GetBytes(entry.BytesValue, 3);
                bool directory = folder != null && folder.Length > 0;
                var row = directory ? folder : file;
                if (row == null) continue;
                var id = PbReader.GetString(row, 1);
                var name = PbReader.GetString(row, directory ? 3u : 2u);
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) continue;
                long time = (long)PbReader.GetUint(row, directory ? 4u : 6u);
                page.Items.Add(new ProtocolGroupFile
                {
                    FileId = id,
                    Name = name,
                    IsFolder = directory,
                    FileCount = directory ? (int)PbReader.GetUint(row, 8) : 0,
                    Size = directory ? 0 : (long)PbReader.GetUint(row, 3),
                    BusId = directory ? 0 : (int)PbReader.GetUint(row, 4, 102),
                    Uploader = PbReader.GetString(row, directory ? 7u : 14u) ?? string.Empty,
                    UploaderId = PbReader.GetUint(row, directory ? 6u : 15u),
                    UploadTime = time > 0 ? DateTimeOffset.FromUnixTimeSeconds(time).ToLocalTime() : default(DateTimeOffset)
                });
            }
            uint next = (uint)PbReader.GetUint(data, 13);
            if (PbReader.GetUint(data, 4) == 0 && next > index)
            {
                page.NextIndex = next;
                page.Context = PbReader.GetBytes(data, 14);
            }
            return page;
        }
    }
}
