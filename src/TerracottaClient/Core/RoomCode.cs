using System;
using System.Numerics;
using System.Text;

namespace TerracottaClient.Core
{
    /// <summary>
    /// 房间邀请码校验（与陶瓦核心一致的规则）：
    /// 形如 U/NNNN-NNNN-SSSS-SSSS，字符集去掉 I 与 O，按 34 进制小端读出的整数需能被 7 整除。
    /// 用于在界面上即时校验用户输入，最终仍以核心的判定为准。
    /// </summary>
    public static class RoomCode
    {
        private const string Chars = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        private const string Template = "U/XXXX-XXXX-XXXX-XXXX";

        private static int Lookup(char c)
        {
            if (c == 'I') c = '1';
            if (c == 'O') c = '0';
            return Chars.IndexOf(c);
        }

        public static bool TryParse(string input, out string code)
        {
            code = null;
            if (string.IsNullOrWhiteSpace(input)) return false;

            var sb = new StringBuilder();
            foreach (char c in input)
            {
                if (char.IsWhiteSpace(c)) continue;
                sb.Append(char.ToUpperInvariant(c));
            }
            string text = sb.ToString();
            if (text.Length < Template.Length) return false;

            for (int start = 0; start + Template.Length <= text.Length; start++)
            {
                if (text[start] != 'U' || text[start + 1] != '/') continue;
                string body = text.Substring(start + 2, Template.Length - 2);
                string parsed;
                if (TryParseBody(body, out parsed))
                {
                    code = parsed;
                    return true;
                }
            }
            return false;
        }

        private static bool TryParseBody(string body, out string code)
        {
            code = null;
            var value = BigInteger.Zero;
            for (int i = body.Length - 1; i >= 0; i--)
            {
                char c = body[i];
                if (i == 4 || i == 9 || i == 14)
                {
                    if (c != '-') return false;
                    continue;
                }
                int v = Lookup(c);
                if (v < 0) return false;
                value = value * 34 + v;
            }
            if (value % 7 != BigInteger.Zero) return false;
            code = FromValue(value);
            return true;
        }

        private static string FromValue(BigInteger value)
        {
            var code = new StringBuilder("U/");
            var networkName = new StringBuilder("scaffolding-mc-");
            var secret = new StringBuilder();

            for (int i = 0; i < 16; i++)
            {
                int idx = (int)(value % 34);
                value /= 34;
                char c = Chars[idx];

                if (i == 4 || i == 8 || i == 12) code.Append('-');
                code.Append(c);

                if (i < 8)
                {
                    if (i == 4) networkName.Append('-');
                    networkName.Append(c);
                }
                else
                {
                    if (i == 12) secret.Append('-');
                    secret.Append(c);
                }
            }

            return code.ToString();
        }

        /// <summary>校验失败时给出的中文原因。</summary>
        public static string Explain(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "请输入房间码";
            string trimmed = input.Trim();
            string code;
            if (TryParse(trimmed, out code)) return null;

            var sb = new StringBuilder();
            foreach (char c in trimmed)
                if (!char.IsWhiteSpace(c)) sb.Append(char.ToUpperInvariant(c));
            string text = sb.ToString();

            if (text.IndexOf("U/", StringComparison.Ordinal) < 0)
                return "房间码应以 U/ 开头，例如 U/ABCD-EFGH-IJKL-MNOP";

            int idx = text.IndexOf("U/", StringComparison.Ordinal);
            if (text.Length - idx < Template.Length)
                return "房间码长度不足，应为 U/XXXX-XXXX-XXXX-XXXX 形式";

            for (int i = 2; i < Template.Length; i++)
            {
                char expect = Template[i];
                char actual = text[idx + i];
                if (expect == '-')
                {
                    if (actual != '-') return "房间码格式有误：第 " + (i + 1) + " 位应为连字符 -";
                }
                else
                {
                    int v = Lookup(actual);
                    if (v < 0) return "房间码包含无效字符 \"" + actual + "\"（仅允许数字与大写字母，不含 I 和 O）";
                }
            }

            return "房间码校验未通过，请确认是否完整复制（房间码需能被核心校验）";
        }
    }
}
