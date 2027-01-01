using System.Runtime.CompilerServices;

namespace RubikTrainer.Api.Services;

/// <summary>
/// Thread-safe WCA-standard 3x3x3 Random-State Scramble Generator using Kociemba's Two-Phase Algorithm.
/// Generates a uniformly random valid 3x3x3 cube state (all 43,252,003,274,489,856,000 states equally likely),
/// enforces WCA Regulation 4b3 (>= 2 moves from solved), and returns the inverse of a <= 21-move two-phase solution.
/// </summary>
public static class WcaScrambler3x3
{
    private const int NTwist = 2187;      // 3^7
    private const int NFlip = 2048;       // 2^11
    private const int NSlice = 495;       // C(12, 4)
    private const int NCp = 40320;        // 8!
    private const int NUdep = 40320;      // 8!
    private const int NSep = 24;          // 4!
    private const int NMoves1 = 18;
    private const int NMoves2 = 10;

    private static readonly string[] MoveNames =
    [
        "U", "U2", "U'",
        "R", "R2", "R'",
        "F", "F2", "F'",
        "D", "D2", "D'",
        "L", "L2", "L'",
        "B", "B2", "B'"
    ];

    // Indices into the 18-move space allowed in Phase 2 (G1 = <U, R2, F2, D, L2, B2>)
    private static readonly int[] Phase2Moves = [0, 1, 2, 4, 7, 9, 10, 11, 13, 16];
    private static readonly int[] Phase2Axis = [0, 0, 0, 1, 2, 3, 3, 3, 4, 5];

    // Basic face turns (CW) in cubie representation
    private static readonly byte[][] BasicCp =
    [
        [3, 0, 1, 2, 4, 5, 6, 7], // U
        [4, 1, 2, 0, 7, 5, 6, 3], // R
        [1, 5, 2, 3, 0, 4, 6, 7], // F
        [0, 1, 2, 3, 5, 6, 7, 4], // D
        [0, 2, 6, 3, 4, 1, 5, 7], // L
        [0, 1, 3, 7, 4, 5, 2, 6], // B
    ];

    private static readonly byte[][] BasicCo =
    [
        [0, 0, 0, 0, 0, 0, 0, 0], // U
        [2, 0, 0, 1, 1, 0, 0, 2], // R
        [1, 2, 0, 0, 2, 1, 0, 0], // F
        [0, 0, 0, 0, 0, 0, 0, 0], // D
        [0, 1, 2, 0, 0, 2, 1, 0], // L
        [0, 0, 1, 2, 0, 0, 2, 1], // B
    ];

    private static readonly byte[][] BasicEp =
    [
        [3, 0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 11], // U
        [8, 1, 2, 3, 11, 5, 6, 7, 4, 9, 10, 0], // R
        [0, 9, 2, 3, 4, 8, 6, 7, 1, 5, 10, 11], // F
        [0, 1, 2, 3, 5, 6, 7, 4, 8, 9, 10, 11], // D
        [0, 1, 10, 3, 4, 5, 9, 7, 8, 2, 6, 11], // L
        [0, 1, 2, 11, 4, 5, 6, 10, 8, 9, 3, 7], // B
    ];

    private static readonly byte[][] BasicEo =
    [
        [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], // U
        [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], // R
        [0, 1, 0, 0, 0, 1, 0, 0, 1, 1, 0, 0], // F
        [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], // D
        [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], // L
        [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1, 1], // B
    ];

    private static readonly Lazy<Tables> LazyTables = new(Tables.Build, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Generates a WCA Random-State 3x3x3 scramble using <see cref="Random.Shared"/>.
    /// </summary>
    public static string Generate(int maxDepth = 21) => Generate(Random.Shared, maxDepth);

    /// <summary>
    /// Generates a WCA Random-State 3x3x3 scramble using the supplied <paramref name="rng"/>
    /// (supports deterministic seeded generation, e.g., for Daily Challenge).
    /// </summary>
    public static string Generate(Random rng, int maxDepth = 21)
    {
        var tables = LazyTables.Value;

        for (int attempt = 0; attempt < 8; attempt++)
        {
            var state = CreateUniformRandomState(rng);
            var solution = Solve(state, tables, maxDepth);
            if (solution is null || solution.Length < 2)
                continue;

            // Invert the solution so applying the returned moves to a solved cube produces `state`
            var scrambleMoves = new string[solution.Length];
            for (int i = 0; i < solution.Length; i++)
            {
                int m = solution[solution.Length - 1 - i];
                int axis = m / 3;
                int pow = m % 3; // 0 = CW, 1 = 180, 2 = CCW
                int invPow = 2 - pow;
                scrambleMoves[i] = MoveNames[axis * 3 + invPow];
            }

            return string.Join(' ', scrambleMoves);
        }

        // Extremely unlikely fallback (never reached in practice)
        return "R U R' U' F2 D2 L2 B2";
    }

    private struct CubieCube
    {
        public byte[] Cp;
        public byte[] Co;
        public byte[] Ep;
        public byte[] Eo;

        public static CubieCube Solved() => new()
        {
            Cp = [0, 1, 2, 3, 4, 5, 6, 7],
            Co = new byte[8],
            Ep = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11],
            Eo = new byte[12],
        };

        public CubieCube Clone() => new()
        {
            Cp = (byte[])Cp.Clone(),
            Co = (byte[])Co.Clone(),
            Ep = (byte[])Ep.Clone(),
            Eo = (byte[])Eo.Clone(),
        };
    }

    private static CubieCube Multiply(in CubieCube a, in CubieCube b)
    {
        var cp = new byte[8];
        var co = new byte[8];
        for (int i = 0; i < 8; i++)
        {
            cp[i] = a.Cp[b.Cp[i]];
            co[i] = (byte)((a.Co[b.Cp[i]] + b.Co[i]) % 3);
        }

        var ep = new byte[12];
        var eo = new byte[12];
        for (int i = 0; i < 12; i++)
        {
            ep[i] = a.Ep[b.Ep[i]];
            eo[i] = (byte)((a.Eo[b.Ep[i]] + b.Eo[i]) & 1);
        }

        return new CubieCube { Cp = cp, Co = co, Ep = ep, Eo = eo };
    }

    private static CubieCube CreateUniformRandomState(Random rng)
    {
        var cp = new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 };
        FisherYates(cp, rng);

        var ep = new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
        FisherYates(ep, rng);

        // Enforce matching permutation parity (even total parity)
        if (GetParity(cp) != GetParity(ep))
        {
            (ep[0], ep[1]) = (ep[1], ep[0]);
        }

        // Corner orientation: first 7 free in {0,1,2}, 8th determined by sum % 3 == 0
        var co = new byte[8];
        int coSum = 0;
        for (int i = 0; i < 7; i++)
        {
            int o = rng.Next(3);
            co[i] = (byte)o;
            coSum += o;
        }
        co[7] = (byte)((3 - (coSum % 3)) % 3);

        // Edge orientation: first 11 free in {0,1}, 12th determined by sum % 2 == 0
        var eo = new byte[12];
        int eoSum = 0;
        for (int i = 0; i < 11; i++)
        {
            int o = rng.Next(2);
            eo[i] = (byte)o;
            eoSum += o;
        }
        eo[11] = (byte)(eoSum & 1);

        return new CubieCube { Cp = cp, Co = co, Ep = ep, Eo = eo };
    }

    private static void FisherYates(byte[] arr, Random rng)
    {
        for (int i = arr.Length - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (arr[i], arr[j]) = (arr[j], arr[i]);
        }
    }

    private static int GetParity(byte[] perm)
    {
        int s = 0;
        for (int i = perm.Length - 1; i >= 1; i--)
            for (int j = i - 1; j >= 0; j--)
                if (perm[j] > perm[i]) s++;
        return s & 1;
    }

    // ---- Coordinate encoders / decoders ----

    private static int GetTwist(byte[] co)
    {
        int ret = 0;
        for (int i = 0; i < 7; i++) ret = ret * 3 + co[i];
        return ret;
    }

    private static void SetTwist(byte[] co, int twist)
    {
        int parity = 0;
        for (int i = 6; i >= 0; i--)
        {
            int v = twist % 3;
            co[i] = (byte)v;
            parity += v;
            twist /= 3;
        }
        co[7] = (byte)((3 - (parity % 3)) % 3);
    }

    private static int GetFlip(byte[] eo)
    {
        int ret = 0;
        for (int i = 0; i < 11; i++) ret = (ret << 1) | eo[i];
        return ret;
    }

    private static void SetFlip(byte[] eo, int flip)
    {
        int parity = 0;
        for (int i = 10; i >= 0; i--)
        {
            int v = flip & 1;
            eo[i] = (byte)v;
            parity ^= v;
            flip >>= 1;
        }
        eo[11] = (byte)parity;
    }

    private static int Cnk(int n, int k)
    {
        if (n < k) return 0;
        if (k > n / 2) k = n - k;
        int s = 1;
        for (int i = n, j = 1; i != n - k; i--, j++)
            s = s * i / j;
        return s;
    }

    private static int GetUDSlice(byte[] ep)
    {
        int s = 0, x = 0;
        for (int j = 11; j >= 0; j--)
        {
            if (ep[j] >= 8)
            {
                s += Cnk(11 - j, x + 1);
                x++;
            }
        }
        return s;
    }

    private static void SetUDSlice(byte[] ep, int idx)
    {
        int x = 3;
        byte other = 0;
        for (int j = 0; j < 12; j++)
        {
            int c = Cnk(11 - j, x + 1);
            if (idx >= c)
            {
                ep[j] = (byte)(8 + (3 - x));
                idx -= c;
                x--;
            }
            else
            {
                ep[j] = other++;
            }
        }
    }

    private static int PermToIdx(byte[] arr, int offset, int len)
    {
        int idx = 0;
        for (int i = len - 1; i >= 1; i--)
        {
            int s = 0;
            for (int j = i - 1; j >= 0; j--)
                if (arr[offset + j] > arr[offset + i]) s++;
            idx = (idx + s) * i;
        }
        return idx;
    }

    private static void IdxToPerm(byte[] arr, int offset, int len, int idx, byte baseVal)
    {
        Span<byte> used = stackalloc byte[len];
        Span<int> order = stackalloc int[len];
        for (int i = 1; i < len; i++)
        {
            order[i] = idx % (i + 1);
            idx /= i + 1;
        }
        for (int i = len - 1; i >= 0; i--)
        {
            int k = order[i];
            int j = len - 1;
            while (used[j] != 0) j--;
            while (k > 0)
            {
                j--;
                while (used[j] != 0) j--;
                k--;
            }
            arr[offset + i] = (byte)(baseVal + j);
            used[j] = 1;
        }
    }

    // ---- Move & Pruning Tables ----

    private sealed class Tables
    {
        public readonly CubieCube[] MoveCubes; // 18 moves
        public readonly ushort[] TwistMove;    // NTwist * 18
        public readonly ushort[] FlipMove;     // NFlip * 18
        public readonly ushort[] SliceMove;    // NSlice * 18

        public readonly ushort[] CpMove;       // NCp * 10
        public readonly ushort[] UdepMove;     // NUdep * 10
        public readonly byte[] SepMove;        // NSep * 10

        public readonly byte[] PrunSliceTwist; // NSlice * NTwist
        public readonly byte[] PrunSliceFlip;  // NSlice * NFlip
        public readonly byte[] PrunSepCp;      // NSep * NCp
        public readonly byte[] PrunSepUdep;    // NSep * NUdep

        private Tables(
            CubieCube[] moveCubes,
            ushort[] twistMove,
            ushort[] flipMove,
            ushort[] sliceMove,
            ushort[] cpMove,
            ushort[] udepMove,
            byte[] sepMove,
            byte[] prunSliceTwist,
            byte[] prunSliceFlip,
            byte[] prunSepCp,
            byte[] prunSepUdep)
        {
            MoveCubes = moveCubes;
            TwistMove = twistMove;
            FlipMove = flipMove;
            SliceMove = sliceMove;
            CpMove = cpMove;
            UdepMove = udepMove;
            SepMove = sepMove;
            PrunSliceTwist = prunSliceTwist;
            PrunSliceFlip = prunSliceFlip;
            PrunSepCp = prunSepCp;
            PrunSepUdep = prunSepUdep;
        }

        public static Tables Build()
        {
            // 1. Build 18 move cubies
            var moveCubes = new CubieCube[NMoves1];
            for (int f = 0; f < 6; f++)
            {
                var cw = new CubieCube
                {
                    Cp = BasicCp[f],
                    Co = BasicCo[f],
                    Ep = BasicEp[f],
                    Eo = BasicEo[f],
                };
                moveCubes[f * 3] = cw;
                moveCubes[f * 3 + 1] = Multiply(cw, cw);
                moveCubes[f * 3 + 2] = Multiply(moveCubes[f * 3 + 1], cw);
            }

            // 2. Phase 1 move tables
            var twistMove = new ushort[NTwist * NMoves1];
            var tmp = CubieCube.Solved();
            for (int i = 0; i < NTwist; i++)
            {
                SetTwist(tmp.Co, i);
                for (int m = 0; m < NMoves1; m++)
                {
                    var next = Multiply(tmp, moveCubes[m]);
                    twistMove[i * NMoves1 + m] = (ushort)GetTwist(next.Co);
                }
            }

            var flipMove = new ushort[NFlip * NMoves1];
            tmp = CubieCube.Solved();
            for (int i = 0; i < NFlip; i++)
            {
                SetFlip(tmp.Eo, i);
                for (int m = 0; m < NMoves1; m++)
                {
                    var next = Multiply(tmp, moveCubes[m]);
                    flipMove[i * NMoves1 + m] = (ushort)GetFlip(next.Eo);
                }
            }

            var sliceMove = new ushort[NSlice * NMoves1];
            tmp = CubieCube.Solved();
            for (int i = 0; i < NSlice; i++)
            {
                SetUDSlice(tmp.Ep, i);
                for (int m = 0; m < NMoves1; m++)
                {
                    var next = Multiply(tmp, moveCubes[m]);
                    sliceMove[i * NMoves1 + m] = (ushort)GetUDSlice(next.Ep);
                }
            }

            // 3. Phase 2 move tables
            var cpMove = new ushort[NCp * NMoves2];
            tmp = CubieCube.Solved();
            for (int i = 0; i < NCp; i++)
            {
                IdxToPerm(tmp.Cp, 0, 8, i, 0);
                for (int j = 0; j < NMoves2; j++)
                {
                    var next = Multiply(tmp, moveCubes[Phase2Moves[j]]);
                    cpMove[i * NMoves2 + j] = (ushort)PermToIdx(next.Cp, 0, 8);
                }
            }

            var udepMove = new ushort[NUdep * NMoves2];
            tmp = CubieCube.Solved();
            for (int i = 0; i < NUdep; i++)
            {
                IdxToPerm(tmp.Ep, 0, 8, i, 0);
                for (int j = 0; j < NMoves2; j++)
                {
                    var next = Multiply(tmp, moveCubes[Phase2Moves[j]]);
                    udepMove[i * NMoves2 + j] = (ushort)PermToIdx(next.Ep, 0, 8);
                }
            }

            var sepMove = new byte[NSep * NMoves2];
            tmp = CubieCube.Solved();
            for (int i = 0; i < NSep; i++)
            {
                IdxToPerm(tmp.Ep, 8, 4, i, 8);
                for (int j = 0; j < NMoves2; j++)
                {
                    var next = Multiply(tmp, moveCubes[Phase2Moves[j]]);
                    sepMove[i * NMoves2 + j] = (byte)PermToIdx(next.Ep, 8, 4);
                }
            }

            // 4. Phase 1 pruning tables (BFS from solved = 0)
            var prunSliceTwist = BuildPrunTable(NSlice, NTwist, sliceMove, twistMove, NMoves1);
            var prunSliceFlip = BuildPrunTable(NSlice, NFlip, sliceMove, flipMove, NMoves1);

            // 5. Phase 2 pruning tables (BFS from solved = 0)
            var prunSepCp = BuildPrunTableByteA(NSep, NCp, sepMove, cpMove, NMoves2);
            var prunSepUdep = BuildPrunTableByteA(NSep, NUdep, sepMove, udepMove, NMoves2);

            return new Tables(
                moveCubes, twistMove, flipMove, sliceMove,
                cpMove, udepMove, sepMove,
                prunSliceTwist, prunSliceFlip, prunSepCp, prunSepUdep);
        }

        private static byte[] BuildPrunTable(int nA, int nB, ushort[] moveA, ushort[] moveB, int nMoves)
        {
            int total = nA * nB;
            var prun = new byte[total];
            Array.Fill(prun, (byte)0xFF);
            prun[0] = 0;

            int done = 1;
            byte depth = 0;
            while (done < total)
            {
                byte nextDepth = (byte)(depth + 1);
                for (int idx = 0; idx < total; idx++)
                {
                    if (prun[idx] != depth) continue;
                    int a = idx / nB;
                    int b = idx % nB;
                    int baseA = a * nMoves;
                    int baseB = b * nMoves;
                    for (int m = 0; m < nMoves; m++)
                    {
                        int nIdx = moveA[baseA + m] * nB + moveB[baseB + m];
                        if (prun[nIdx] == 0xFF)
                        {
                            prun[nIdx] = nextDepth;
                            done++;
                        }
                    }
                }
                depth = nextDepth;
            }
            return prun;
        }

        private static byte[] BuildPrunTableByteA(int nA, int nB, byte[] moveA, ushort[] moveB, int nMoves)
        {
            int total = nA * nB;
            var prun = new byte[total];
            Array.Fill(prun, (byte)0xFF);
            prun[0] = 0;

            int done = 1;
            byte depth = 0;
            while (done < total)
            {
                byte nextDepth = (byte)(depth + 1);
                for (int idx = 0; idx < total; idx++)
                {
                    if (prun[idx] != depth) continue;
                    int a = idx / nB;
                    int b = idx % nB;
                    int baseA = a * nMoves;
                    int baseB = b * nMoves;
                    for (int m = 0; m < nMoves; m++)
                    {
                        int nIdx = moveA[baseA + m] * nB + moveB[baseB + m];
                        if (prun[nIdx] == 0xFF)
                        {
                            prun[nIdx] = nextDepth;
                            done++;
                        }
                    }
                }
                depth = nextDepth;
            }
            return prun;
        }
    }

    // ---- Two-Phase IDA* Solver ----

    private static int[]? Solve(in CubieCube initial, Tables t, int maxDepth)
    {
        int twist0 = GetTwist(initial.Co);
        int flip0 = GetFlip(initial.Eo);
        int slice0 = GetUDSlice(initial.Ep);

        var p1Moves = new int[maxDepth + 1];
        var p2Moves = new int[maxDepth + 1];
        int[]? bestSolution = null;
        int currentMaxLen = maxDepth;
        int probes = 0;
        const int maxProbes = 200_000;

        for (int depth1 = 0; depth1 <= Math.Min(12, currentMaxLen); depth1++)
        {
            if (SearchPhase1(
                in initial, t, twist0, flip0, slice0,
                depth1, 0, -1,
                p1Moves, p2Moves,
                ref currentMaxLen, ref bestSolution, ref probes, maxProbes))
            {
                if (bestSolution is not null && bestSolution.Length <= maxDepth)
                    return bestSolution;
            }
            if (probes >= maxProbes && bestSolution is not null)
                return bestSolution;
        }

        return bestSolution;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool SearchPhase1(
        in CubieCube initial,
        Tables t,
        int twist,
        int flip,
        int slice,
        int depthLeft,
        int depthUsed,
        int lastAxis,
        int[] p1Moves,
        int[] p2Moves,
        ref int maxTotalLen,
        ref int[]? bestSolution,
        ref int probes,
        int maxProbes)
    {
        if (depthLeft == 0)
        {
            if (twist != 0 || flip != 0 || slice != 0)
                return false;

            // Compute exact G1 state by applying Phase 1 moves to initial cubie
            var g1 = initial;
            for (int i = 0; i < depthUsed; i++)
                g1 = Multiply(g1, t.MoveCubes[p1Moves[i]]);

            int cp = PermToIdx(g1.Cp, 0, 8);
            int udep = PermToIdx(g1.Ep, 0, 8);
            int sep = PermToIdx(g1.Ep, 8, 4);

            int maxDepth2 = maxTotalLen - depthUsed;
            int minDepth2 = Math.Max(t.PrunSepCp[sep * NCp + cp], t.PrunSepUdep[sep * NUdep + udep]);
            if (minDepth2 > maxDepth2)
                return false;

            int p2LastAxis = depthUsed > 0 ? p1Moves[depthUsed - 1] / 3 : -1;

            for (int depth2 = minDepth2; depth2 <= maxDepth2; depth2++)
            {
                if (SearchPhase2(t, cp, udep, sep, depth2, 0, p2LastAxis, p2Moves, ref probes, maxProbes))
                {
                    int totalLen = depthUsed + depth2;
                    var sol = new int[totalLen];
                    Array.Copy(p1Moves, 0, sol, 0, depthUsed);
                    for (int i = 0; i < depth2; i++)
                        sol[depthUsed + i] = Phase2Moves[p2Moves[i]];
                    bestSolution = sol;
                    maxTotalLen = totalLen - 1;
                    return true;
                }
                if (probes >= maxProbes)
                    return false;
            }
            return false;
        }

        int twistBase = twist * NMoves1;
        int flipBase = flip * NMoves1;
        int sliceBase = slice * NMoves1;

        for (int m = 0; m < NMoves1; m++)
        {
            int axis = m / 3;
            // Prune same face and redundant opposite-face order (e.g. D after U, L after R, B after F)
            if (axis == lastAxis || (lastAxis >= 0 && axis == lastAxis - 3))
                continue;

            int nTwist = t.TwistMove[twistBase + m];
            int nFlip = t.FlipMove[flipBase + m];
            int nSlice = t.SliceMove[sliceBase + m];

            int h = Math.Max(
                t.PrunSliceTwist[nSlice * NTwist + nTwist],
                t.PrunSliceFlip[nSlice * NFlip + nFlip]);

            if (h > depthLeft - 1)
                continue;

            // Skip Phase 1 sequences that already land in G1 before depthLeft == 0
            if (h == 0 && depthLeft > 1)
                continue;

            p1Moves[depthUsed] = m;
            probes++;
            if (SearchPhase1(
                in initial, t, nTwist, nFlip, nSlice,
                depthLeft - 1, depthUsed + 1, axis,
                p1Moves, p2Moves,
                ref maxTotalLen, ref bestSolution, ref probes, maxProbes))
            {
                return true;
            }
            if (probes >= maxProbes)
                return false;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool SearchPhase2(
        Tables t,
        int cp,
        int udep,
        int sep,
        int depthLeft,
        int depthUsed,
        int lastAxis,
        int[] p2Moves,
        ref int probes,
        int maxProbes)
    {
        if (depthLeft == 0)
            return cp == 0 && udep == 0 && sep == 0;

        int cpBase = cp * NMoves2;
        int udepBase = udep * NMoves2;
        int sepBase = sep * NMoves2;

        for (int j = 0; j < NMoves2; j++)
        {
            int axis = Phase2Axis[j];
            if (axis == lastAxis || (lastAxis >= 0 && axis == lastAxis - 3))
                continue;

            int nCp = t.CpMove[cpBase + j];
            int nUdep = t.UdepMove[udepBase + j];
            int nSep = t.SepMove[sepBase + j];

            int h = Math.Max(
                t.PrunSepCp[nSep * NCp + nCp],
                t.PrunSepUdep[nSep * NUdep + nUdep]);

            if (h > depthLeft - 1)
                continue;

            p2Moves[depthUsed] = j;
            probes++;
            if (SearchPhase2(t, nCp, nUdep, nSep, depthLeft - 1, depthUsed + 1, axis, p2Moves, ref probes, maxProbes))
                return true;

            if (probes >= maxProbes)
                return false;
        }

        return false;
    }
}
