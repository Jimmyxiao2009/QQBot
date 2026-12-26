using QQBot.Protocol.Messaging;
using QQBot.Protocol.Wire;

namespace QQBot.Protocol.Messaging
{
    public static class FaceCodec
    {
        public static void Append(PbWriter parent, uint field, Face face)
        {
            parent.Bytes(field, elem =>
            {
                if (face.Id <= 255)
                {
                    elem.Bytes(2, classic =>
                    {
                        classic.Uint(1, (ulong)face.Id);
                        int code = 0x1441 + face.Id;
                        classic.Bytes(2, new byte[] { (byte)(code >> 8), (byte)code });
                        classic.Bytes(11, new byte[] { 0, 1, 0, 4, 82, 204, 245, 208 });
                    });
                    return;
                }
                elem.Bytes(53, common =>
                {
                    common.Uint(1, 33);
                    common.Bytes(2, payload =>
                    {
                        payload.Uint(1, (ulong)face.Id);
                        payload.String(2, "/" + face.Name);
                        payload.String(3, "/" + face.Name);
                    });
                    common.Uint(3, 1);
                });
            });
        }
    }
}
