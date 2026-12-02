// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// Fills closed polygons and reports how much of each pixel they cover, anti-aliased.
/// </summary>
/// <remarks>
/// It computes the exact area of the shape inside each pixel, like the analytic anti-aliasing of Skia and FreeType,
/// not an estimate from samples. Each edge adds the signed area it sweeps to an accumulation buffer, one row at a
/// time; the running sum along a row is then the coverage of each pixel. Overlapping contours of the same winding are
/// clamped to full coverage.
/// </remarks>
internal sealed class CoverageRasterizer
{
    private readonly int _width;
    private readonly int _height;
    private readonly float[] _accumulation;

    public CoverageRasterizer(int width, int height)
    {
        _width = width;
        _height = height;

        // Two spare columns: an edge that ends at the right border adds to the pixel after it.
        _accumulation = new float[((width + 2) * height) + 2];
    }

    /// <summary>
    /// Adds the edge from (<paramref name="x0"/>, <paramref name="y0"/>) to (<paramref name="x1"/>, <paramref name="y1"/>)
    /// in pixels, y down. Closing a polygon is up to the caller.
    /// </summary>
    /// <param name="x0">The start x.</param>
    /// <param name="y0">The start y.</param>
    /// <param name="x1">The end x.</param>
    /// <param name="y1">The end y.</param>
    public void AddEdge(float x0, float y0, float x1, float y1)
    {
        if (y0 == y1)
        {
            return;
        }

        float direction;
        if (y0 < y1)
        {
            direction = 1;
        }
        else
        {
            direction = -1;
            (x0, y0, x1, y1) = (x1, y1, x0, y0);
        }

        var dxdy = (x1 - x0) / (y1 - y0);
        var x = x0;
        var yStart = 0;
        if (y0 > 0)
        {
            yStart = (int)MathF.Floor(y0);
        }
        else
        {
            x -= y0 * dxdy;
        }

        var yEnd = Math.Min(_height, (int)MathF.Ceiling(y1));
        var stride = _width + 2;
        for (var y = yStart; y < yEnd; y++)
        {
            var row = y * stride;
            var dy = Math.Min(y + 1, y1) - Math.Max(y, y0);
            var xNext = x + (dxdy * dy);
            var d = dy * direction;
            var (left, right) = x < xNext ? (x, xNext) : (xNext, x);
            left = Math.Clamp(left, 0, _width);
            right = Math.Clamp(right, 0, _width);
            var leftFloor = MathF.Floor(left);
            var leftIndex = (int)leftFloor;
            var rightCeil = MathF.Ceiling(right);
            var rightIndex = (int)rightCeil;
            if (rightIndex <= leftIndex + 1)
            {
                // The edge stays inside one pixel in this row.
                var middle = (0.5f * (left + right)) - leftFloor;
                _accumulation[row + leftIndex] += d - (d * middle);
                _accumulation[row + leftIndex + 1] += d * middle;
            }
            else
            {
                // The edge crosses several pixels: a trapezoid of area per pixel.
                var s = 1 / (right - left);
                var leftFraction = left - leftFloor;
                var a0 = 0.5f * s * (1 - leftFraction) * (1 - leftFraction);
                var rightFraction = right - rightCeil + 1;
                var am = 0.5f * s * rightFraction * rightFraction;
                _accumulation[row + leftIndex] += d * a0;
                if (rightIndex == leftIndex + 2)
                {
                    _accumulation[row + leftIndex + 1] += d * (1 - a0 - am);
                }
                else
                {
                    var a1 = s * (1.5f - leftFraction);
                    _accumulation[row + leftIndex + 1] += d * (a1 - a0);
                    for (var xi = leftIndex + 2; xi < rightIndex - 1; xi++)
                    {
                        _accumulation[row + xi] += d * s;
                    }

                    var a2 = a1 + ((rightIndex - leftIndex - 3) * s);
                    _accumulation[row + rightIndex - 1] += d * (1 - a2 - am);
                }

                _accumulation[row + rightIndex] += d * am;
            }

            x = xNext;
        }
    }

    /// <summary>
    /// Reads the coverage of every pixel, 0 to 255, row by row.
    /// </summary>
    /// <returns>The coverage, <c>width * height</c> bytes.</returns>
    public byte[] ToCoverage()
    {
        var coverage = new byte[_width * _height];
        var stride = _width + 2;
        for (var y = 0; y < _height; y++)
        {
            var sum = 0f;
            for (var x = 0; x < _width; x++)
            {
                sum += _accumulation[(y * stride) + x];
                coverage[(y * _width) + x] = (byte)Math.Min(255, (int)((MathF.Min(MathF.Abs(sum), 1f) * 255f) + 0.5f));
            }
        }

        return coverage;
    }
}
