// QR-код для входа в Яндекс: байтовый режим, уровень коррекции M, версия подбирается по длине.
// Алгоритм — по ISO/IEC 18004, устройство — как у генератора Project Nayuki (MIT)
using System;
using System.Collections.Generic;
using System.Text;

static class Qr
{
    // уровень M: кодовых слов коррекции на блок и число блоков, по версиям 1–40
    static readonly int[] EccPerBlock = { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28,
        28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28 };
    static readonly int[] Blocks = { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28,
        29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49 };

    static int RawModules(int v)
    {
        int r = (16 * v + 128) * v + 64;
        if (v >= 2)
        {
            int n = v / 7 + 2;
            r -= (25 * n - 10) * n - 55;
            if (v >= 7) r -= 36;
        }
        return r;
    }
    static int DataCodewords(int v) { return RawModules(v) / 8 - EccPerBlock[v] * Blocks[v]; }

    static int GfMul(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11d);
            z ^= ((y >> i) & 1) * x;
        }
        return z;
    }

    static int[] RsDivisor(int degree)
    {
        int[] r = new int[degree];
        r[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                r[j] = GfMul(r[j], root);
                if (j + 1 < degree) r[j] ^= r[j + 1];
            }
            root = GfMul(root, 2);
        }
        return r;
    }

    static int[] RsRemainder(List<int> data, int[] div)
    {
        int[] r = new int[div.Length];
        foreach (int b in data)
        {
            int f = b ^ r[0];
            Array.Copy(r, 1, r, 0, r.Length - 1);
            r[r.Length - 1] = 0;
            for (int i = 0; i < div.Length; i++) r[i] ^= GfMul(div[i], f);
        }
        return r;
    }

    static List<int> AlignPositions(int v, int size)
    {
        List<int> r = new List<int>();
        if (v == 1) return r;
        int n = v / 7 + 2;
        int step = v == 32 ? 26 : (int)Math.Ceiling((v * 4 + 4) / (double)(n * 2 - 2)) * 2;
        r.Add(6);
        for (int p = size - 7; r.Count < n; p -= step) r.Insert(1, p);
        return r;
    }

    // модули [y, x]: true — тёмный
    public static bool[,] Encode(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int v = 1;
        for (; v <= 40; v++) if (4 + (v <= 9 ? 8 : 16) + bytes.Length * 8 <= DataCodewords(v) * 8) break;
        if (v > 40) throw new ArgumentException("QR: слишком длинный текст");

        List<int> bits = new List<int>();
        Action<int, int> put = (val, len) => { for (int i = len - 1; i >= 0; i--) bits.Add((val >> i) & 1); };
        put(4, 4);
        put(bytes.Length, v <= 9 ? 8 : 16);
        foreach (byte b in bytes) put(b, 8);
        int cap = DataCodewords(v) * 8;
        put(0, Math.Min(4, cap - bits.Count));
        put(0, (8 - bits.Count % 8) % 8);
        for (int pad = 0xec; bits.Count < cap; pad ^= 0xec ^ 0x11) put(pad, 8);
        List<int> data = new List<int>();
        for (int i = 0; i < bits.Count; i += 8)
        {
            int b = 0;
            for (int j = 0; j < 8; j++) b = (b << 1) | bits[i + j];
            data.Add(b);
        }

        int nb = Blocks[v], eccLen = EccPerBlock[v];
        int raw = RawModules(v) / 8;
        int nShort = nb - raw % nb, shortLen = raw / nb;
        int[] div = RsDivisor(eccLen);
        List<List<int>> blocks = new List<List<int>>();
        for (int i = 0, k = 0; i < nb; i++)
        {
            int len = shortLen - eccLen + (i < nShort ? 0 : 1);
            List<int> dat = data.GetRange(k, len);
            k += len;
            int[] ecc = RsRemainder(dat, div);
            if (i < nShort) dat.Add(0);
            dat.AddRange(ecc);
            blocks.Add(dat);
        }
        List<int> words = new List<int>();
        for (int i = 0; i < blocks[0].Count; i++)
            for (int j = 0; j < nb; j++)
                if (i != shortLen - eccLen || j >= nShort) words.Add(blocks[j][i]);

        int size = v * 4 + 17;
        bool[,] mod = new bool[size, size], fn = new bool[size, size];
        Action<int, int, bool> setF = (x, y, dark) => { mod[y, x] = dark; fn[y, x] = true; };
        for (int i = 0; i < size; i++) { setF(6, i, i % 2 == 0); setF(i, 6, i % 2 == 0); }
        Action<int, int> finder = (cx, cy) =>
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy, d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (x >= 0 && x < size && y >= 0 && y < size) setF(x, y, d != 2 && d != 4);
                }
        };
        finder(3, 3); finder(size - 4, 3); finder(3, size - 4);
        List<int> al = AlignPositions(v, size);
        int na = al.Count;
        for (int i = 0; i < na; i++)
            for (int j = 0; j < na; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == na - 1) || (i == na - 1 && j == 0)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        setF(al[i] + dx, al[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        Action<int> drawFormat = mask =>
        {
            int d = mask;   // уровень M кодируется нулями
            int rem = d;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int b = ((d << 10) | rem) ^ 0x5412;
            Func<int, bool> bit = i => ((b >> i) & 1) != 0;
            for (int i = 0; i <= 5; i++) setF(8, i, bit(i));
            setF(8, 7, bit(6)); setF(8, 8, bit(7)); setF(7, 8, bit(8));
            for (int i = 9; i < 15; i++) setF(14 - i, 8, bit(i));
            for (int i = 0; i < 8; i++) setF(size - 1 - i, 8, bit(i));
            for (int i = 8; i < 15; i++) setF(8, size - 15 + i, bit(i));
            setF(8, size - 8, true);
        };
        drawFormat(0);
        if (v >= 7)
        {
            int rem = v;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1f25);
            int b = (v << 12) | rem;
            for (int i = 0; i < 18; i++)
            {
                bool dark = ((b >> i) & 1) != 0;
                int a = size - 11 + i % 3, c = i / 3;
                setF(a, c, dark); setF(c, a, dark);
            }
        }
        int n = 0;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool up = ((right + 1) & 2) == 0;
                    int y = up ? size - 1 - vert : vert;
                    if (!fn[y, x] && n < words.Count * 8)
                    {
                        mod[y, x] = ((words[n >> 3] >> (7 - (n & 7))) & 1) != 0;
                        n++;
                    }
                }
        }
        Func<int, int, int, bool> masked = (m, x, y) =>
        {
            switch (m)
            {
                case 0: return (x + y) % 2 == 0;
                case 1: return y % 2 == 0;
                case 2: return x % 3 == 0;
                case 3: return (x + y) % 3 == 0;
                case 4: return (x / 3 + y / 2) % 2 == 0;
                case 5: return (x * y) % 2 + (x * y) % 3 == 0;
                case 6: return ((x * y) % 2 + (x * y) % 3) % 2 == 0;
                default: return ((x + y) % 2 + (x * y) % 3) % 2 == 0;
            }
        };
        Action<int> applyMask = m =>
        {
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    if (!fn[y, x] && masked(m, x, y)) mod[y, x] = !mod[y, x];
        };
        int best = 0, bestScore = int.MaxValue;
        for (int m = 0; m < 8; m++)
        {
            applyMask(m);
            drawFormat(m);
            int s = Penalty(mod, size);
            if (s < bestScore) { bestScore = s; best = m; }
            applyMask(m);
        }
        applyMask(best);
        drawFormat(best);
        return mod;
    }

    // штраф маски: длинные ряды, квадраты 2×2, узоры как у поисковых меток, баланс тёмного
    static int Penalty(bool[,] mod, int size)
    {
        int score = 0, dark = 0;
        int[] f1 = { 1, 0, 1, 1, 1, 0, 1, 0, 0, 0, 0 }, f2 = { 0, 0, 0, 0, 1, 0, 1, 1, 1, 0, 1 };
        for (int pass = 0; pass < 2; pass++)
        {
            for (int a = 0; a < size; a++)
            {
                int run = 1;
                for (int b = 0; b < size; b++)
                {
                    bool c = pass == 1 ? mod[b, a] : mod[a, b];
                    if (b > 0)
                    {
                        bool p = pass == 1 ? mod[b - 1, a] : mod[a, b - 1];
                        if (c == p) run++;
                        else { if (run >= 5) score += run - 2; run = 1; }
                    }
                    if (b + 11 <= size)
                    {
                        bool m1 = true, m2 = true;
                        for (int k = 0; k < 11 && (m1 || m2); k++)
                        {
                            int q = (pass == 1 ? mod[b + k, a] : mod[a, b + k]) ? 1 : 0;
                            if (q != f1[k]) m1 = false;
                            if (q != f2[k]) m2 = false;
                        }
                        if (m1) score += 40;
                        if (m2) score += 40;
                    }
                }
                if (run >= 5) score += run - 2;
            }
        }
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                bool c = mod[y, x];
                if (c) dark++;
                if (x < size - 1 && y < size - 1 && c == mod[y, x + 1] && c == mod[y + 1, x] && c == mod[y + 1, x + 1]) score += 3;
            }
        int total = size * size;
        score += ((int)Math.Ceiling(Math.Abs(dark * 20 - total * 10) / (double)total) - 1) * 10;
        return score;
    }
}
