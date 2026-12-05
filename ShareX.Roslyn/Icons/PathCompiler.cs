#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

namespace ShareX.Roslyn.Icons
{
    public sealed partial class IconGenerator
    {
        /// <summary>
        /// Writes the data of an SVG path as absolute M, L, C, Q, A, Z and O (an open figure ends) commands: relative commands,
        /// H and V, and the smooth curves S and T become the commands Avalonia's StreamGeometryContext has.
        /// </summary>
        private sealed class PathCompiler
        {
            private readonly string _text;
            private int _position;
            private IconData _data = null!;

            private double _x, _y;
            private double _startX, _startY;
            private double _controlX, _controlY;
            private bool _open;

            public PathCompiler(string text)
            {
                _text = text;
            }

            public void Write(IconData data)
            {
                _data = data;
                char command = ' ';
                char previous = ' ';

                while (true)
                {
                    SkipSeparators();

                    if (_position >= _text.Length)
                    {
                        break;
                    }

                    char c = _text[_position];

                    if (char.IsLetter(c))
                    {
                        command = c;
                        _position++;

                        if (command == 'Z' || command == 'z')
                        {
                            Close();
                            previous = 'Z';
                            continue;
                        }
                    }
                    else if (command == ' ' || command == 'Z' || command == 'z')
                    {
                        throw new SvgException("Unexpected character '" + c + "' in the path data.");
                    }
                    else if (command == 'M')
                    {
                        // Coordinates that follow a moveto are linetos.
                        command = 'L';
                    }
                    else if (command == 'm')
                    {
                        command = 'l';
                    }

                    bool relative = char.IsLower(command);
                    char upper = char.ToUpperInvariant(command);
                    double ox = relative ? _x : 0;
                    double oy = relative ? _y : 0;

                    switch (upper)
                    {
                        case 'M':
                            {
                                double x = Number() + ox, y = Number() + oy;
                                End();
                                _data.Byte('M');
                                _data.Coordinate(x);
                                _data.Coordinate(y);
                                _open = true;
                                _x = _startX = x;
                                _y = _startY = y;
                                break;
                            }

                        case 'L':
                            {
                                double x = Number() + ox, y = Number() + oy;
                                Begin();
                                Line(x, y);
                                break;
                            }

                        case 'H':
                            {
                                double x = Number() + ox;
                                Begin();
                                Line(x, _y);
                                break;
                            }

                        case 'V':
                            {
                                double y = Number() + oy;
                                Begin();
                                Line(_x, y);
                                break;
                            }

                        case 'C':
                            {
                                double x1 = Number() + ox, y1 = Number() + oy, x2 = Number() + ox, y2 = Number() + oy, x = Number() + ox, y = Number() + oy;
                                Begin();
                                Cubic(x1, y1, x2, y2, x, y);
                                break;
                            }

                        case 'S':
                            {
                                double x2 = Number() + ox, y2 = Number() + oy, x = Number() + ox, y = Number() + oy;
                                Begin();
                                bool smooth = previous == 'C' || previous == 'S';
                                Cubic(smooth ? 2 * _x - _controlX : _x, smooth ? 2 * _y - _controlY : _y, x2, y2, x, y);
                                break;
                            }

                        case 'Q':
                            {
                                double x1 = Number() + ox, y1 = Number() + oy, x = Number() + ox, y = Number() + oy;
                                Begin();
                                Quadratic(x1, y1, x, y);
                                break;
                            }

                        case 'T':
                            {
                                double x = Number() + ox, y = Number() + oy;
                                Begin();
                                bool smooth = previous == 'Q' || previous == 'T';
                                Quadratic(smooth ? 2 * _x - _controlX : _x, smooth ? 2 * _y - _controlY : _y, x, y);
                                break;
                            }

                        case 'A':
                            {
                                double rx = Number(), ry = Number(), angle = Number();
                                int large = Flag(), sweep = Flag();
                                double x = Number() + ox, y = Number() + oy;
                                Begin();
                                _data.Byte('A');
                                _data.Coordinate(x);
                                _data.Coordinate(y);
                                _data.Number(rx);
                                _data.Number(ry);
                                _data.Number(angle);
                                _data.Byte(large | (sweep << 1));
                                _x = x;
                                _y = y;
                                break;
                            }

                        default:
                            throw new SvgException("Unknown path command '" + command + "'.");
                    }

                    previous = upper;
                }

                End();
            }

            private void Line(double x, double y)
            {
                _data.Byte('L');
                _data.Coordinate(x);
                _data.Coordinate(y);
                _x = x;
                _y = y;
            }

            private void Cubic(double x1, double y1, double x2, double y2, double x, double y)
            {
                _data.Byte('C');

                foreach (double value in new[] { x1, y1, x2, y2, x, y })
                {
                    _data.Coordinate(value);
                }

                _controlX = x2;
                _controlY = y2;
                _x = x;
                _y = y;
            }

            private void Quadratic(double x1, double y1, double x, double y)
            {
                _data.Byte('Q');

                foreach (double value in new[] { x1, y1, x, y })
                {
                    _data.Coordinate(value);
                }

                _controlX = x1;
                _controlY = y1;
                _x = x;
                _y = y;
            }

            // A drawing command after a closed figure starts a new figure at the current point.
            private void Begin()
            {
                if (!_open)
                {
                    _data.Byte('M');
                    _data.Coordinate(_x);
                    _data.Coordinate(_y);
                    _startX = _x;
                    _startY = _y;
                    _open = true;
                }
            }

            private void End()
            {
                if (_open)
                {
                    _data.Byte('O');
                    _open = false;
                }
            }

            private void Close()
            {
                if (_open)
                {
                    _data.Byte('Z');
                    _open = false;
                }

                _x = _startX;
                _y = _startY;
            }

            private void SkipSeparators()
            {
                while (_position < _text.Length && (char.IsWhiteSpace(_text[_position]) || _text[_position] == ','))
                {
                    _position++;
                }
            }

            private double Number()
            {
                SkipSeparators();

                if (_position >= _text.Length)
                {
                    throw new SvgException("The path data ends inside a command.");
                }

                return SvgCompiler.ReadNumber(_text, ref _position);
            }

            private int Flag()
            {
                SkipSeparators();

                if (_position >= _text.Length || (_text[_position] != '0' && _text[_position] != '1'))
                {
                    throw new SvgException("An arc flag in the path data is not 0 or 1.");
                }

                return _text[_position++] - '0';
            }
        }
    }
}
