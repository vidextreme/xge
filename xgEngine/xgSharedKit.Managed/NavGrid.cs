// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    public readonly record struct NavCell(int X, int Y);

    // Paths over a grid of cells, for tile maps, tactics and board games. It has nothing to do with the navmesh and needs no
    // Nav Surface. Every cell starts at cost 1; 0 is blocked. Not thread-safe: use one per thread.
    public sealed class NavGrid
    {
        private const float Diagonal = 1.41421356f;
        private static readonly (int X, int Y)[] _ways = { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

        private readonly float[] _costs;
        private readonly float[] _reached;
        private readonly int[] _from;
        // Which search a cell's values belong to: +0 seen, +1 done.
        private readonly int[] _stamps;
        private readonly PriorityQueue<int, (float Total, float Left)> _open = new();
        private int _search;
        private bool _isSmallestStale;
        private float _smallest = 1.0f;

        public NavGrid(int width, int height)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
            Width = width;
            Height = height;
            int cells = checked(width * height);
            _costs = new float[cells];
            _reached = new float[cells];
            _from = new int[cells];
            _stamps = new int[cells];
            Array.Fill(_costs, 1.0f);
        }

        public int Width { get; }
        public int Height { get; }
        // Steps to the four corners too, unless a blocked cell is beside the step.
        public bool AllowDiagonals { get; set; } = true;

        public bool Contains(NavCell cell) => (uint)cell.X < (uint)Width && (uint)cell.Y < (uint)Height;

        // The cost of stepping onto the cell: 1 is plain ground, 0 is blocked.
        public float this[int x, int y]
        {
            get => _costs[Index(x, y)];
            set
            {
                if (!float.IsFinite(value) || value < 0.0f)
                    throw new ArgumentOutOfRangeException(nameof(value), "A cost is 0 (blocked) or more");
                _costs[Index(x, y)] = value;
                _isSmallestStale = true;
            }
        }

        public bool IsBlocked(NavCell cell) => !Contains(cell) || _costs[cell.Y * Width + cell.X] <= 0.0f;

        public void SetBlocked(int x, int y, bool blocked = true) => this[x, y] = blocked ? 0.0f : 1.0f;

        // Fills path with the cells from from to to, both included. False, with an empty path, when there is no way. The start
        // may be blocked, so a unit can leave the cell it stands on.
        public bool FindPath(NavCell from, NavCell to, List<NavCell> path) => FindPath(from, to, path, out _);

        public bool FindPath(NavCell from, NavCell to, List<NavCell> path, out float cost)
        {
            path.Clear();
            cost = 0.0f;
            if (!Contains(from) || IsBlocked(to) && from != to)
                return false;
            int goal = Search(from, to, float.PositiveInfinity, null);
            if (goal < 0)
                return false;
            cost = _reached[goal];
            for (int at = goal; at >= 0; at = _from[at])
                path.Add(new NavCell(at % Width, at / Width));
            path.Reverse();
            return true;
        }

        // Every cell that can be reached for at most budget, with its cost: where a unit may move this turn.
        public void FindReachable(NavCell from, float budget, Dictionary<NavCell, float> cells)
        {
            cells.Clear();
            if (Contains(from) && budget >= 0.0f)
                Search(from, null, budget, cells);
        }

        private int Index(int x, int y) => Contains(new NavCell(x, y)) ? y * Width + x : throw new ArgumentOutOfRangeException(nameof(x), $"({x}, {y}) is outside the {Width} x {Height} grid");

        private int Search(NavCell from, NavCell? to, float budget, Dictionary<NavCell, float>? found)
        {
            if (_search >= int.MaxValue - 2)
            {
                Array.Clear(_stamps);
                _search = 0;
            }
            _search += 2;
            float least = to is null ? 0.0f : SmallestCost();
            _open.Clear();
            int start = from.Y * Width + from.X;
            int goal = to is { } t ? t.Y * Width + t.X : -1;
            _stamps[start] = _search;
            _reached[start] = 0.0f;
            _from[start] = -1;
            _open.Enqueue(start, (0.0f, 0.0f));
            int ways = AllowDiagonals ? 8 : 4;
            while (_open.TryDequeue(out int at, out _))
            {
                if (_stamps[at] == _search + 1)
                    continue;
                _stamps[at] = _search + 1;
                int x = at % Width, y = at / Width;
                found?.Add(new NavCell(x, y), _reached[at]);
                if (at == goal)
                    return at;
                for (int i = 0; i < ways; i++)
                {
                    NavCell next = new(x + _ways[i].X, y + _ways[i].Y);
                    if (IsBlocked(next) || i >= 4 && (IsBlocked(new NavCell(next.X, y)) || IsBlocked(new NavCell(x, next.Y))))
                        continue;
                    int index = next.Y * Width + next.X;
                    float reached = _reached[at] + _costs[index] * (i >= 4 ? Diagonal : 1.0f);
                    if (reached > budget || _stamps[index] == _search + 1 || _stamps[index] == _search && reached >= _reached[index])
                        continue;
                    _stamps[index] = _search;
                    _reached[index] = reached;
                    _from[index] = at;
                    float left = to is { } target ? Estimate(next, target) * least : 0.0f;
                    _open.Enqueue(index, (reached + left, left));
                }
            }
            return -1;
        }

        private float Estimate(NavCell a, NavCell b)
        {
            int x = Math.Abs(a.X - b.X), y = Math.Abs(a.Y - b.Y);
            return AllowDiagonals ? Math.Max(x, y) + (Diagonal - 1.0f) * Math.Min(x, y) : x + y;
        }

        private float SmallestCost()
        {
            if (!_isSmallestStale)
                return _smallest;
            _smallest = float.PositiveInfinity;
            foreach (float cost in _costs)
                if (cost > 0.0f && cost < _smallest)
                    _smallest = cost;
            if (float.IsInfinity(_smallest))
                _smallest = 0.0f;
            _isSmallestStale = false;
            return _smallest;
        }
    }
}
