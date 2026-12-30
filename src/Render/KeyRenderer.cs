namespace Loupedeck.T3CodePlugin.Render
{
    using System;
    using System.Collections.Generic;

    using Loupedeck.T3CodePlugin.T3;

    using SkiaSharp;

    using ThreadState = Loupedeck.T3CodePlugin.T3.ThreadState;

    // Times are in seconds. SinceChange and SincePress are large when no one-shot animation is due.
    public readonly record struct Motion(Double Time, Double SinceChange = 1e9, Double SincePress = 1e9);

    // Draws every key. All coordinates are in a 116-unit square that is scaled to the key's pixel size.
    public static class KeyRenderer
    {
        private const Single Side = 116f;
        private const Single Pad = 10f;
        private const Single TitleTop = 31f, TitleBottom = 93f;
        private const Single FooterBaseline = 103f;

        private static readonly SKColor Background = new(7, 8, 11);
        private static readonly SKColor Ink = new(244, 245, 247);
        private static readonly SKColor SoftInk = new(190, 193, 202);
        private static readonly SKColor Dim = new(140, 143, 154);
        private static readonly SKColor DarkInk = new(27, 19, 0);
        private static readonly SKColor Blue = new(77, 142, 255);
        private static readonly SKColor Sky = new(69, 200, 245);
        private static readonly SKColor Indigo = new(146, 136, 255);
        private static readonly SKColor Amber = new(255, 178, 36);
        private static readonly SKColor Red = new(255, 92, 92);
        private static readonly SKColor Green = new(48, 209, 124);
        private static readonly SKColor Gray = new(122, 125, 136);
        private static readonly SKColor Purple = new(168, 123, 255);

        // SF Compact is Apple's typeface for very small screens. It is narrower than SF Pro, so more of a title fits.
        private static readonly SKTypeface Regular = Face(500), Semibold = Face(600), Bold = Face(700);
        private static readonly Object Gate = new();

        private static SKTypeface Face(Int32 weight) =>
            SKFontManager.Default.MatchFamily(".SF Compact", new SKFontStyle(weight, 5, SKFontStyleSlant.Upright)) ?? SKTypeface.Default;

        private sealed record Look(String Label, SKColor Color, Single Aura, SKColor Title);

        private static Look LookOf(ThreadState state) => state switch
        {
            ThreadState.NeedsYou => new("NEEDS YOU", Amber, 0, DarkInk),
            ThreadState.Running => new("WORKING", Blue, 0.30f, Ink),
            ThreadState.Starting => new("STARTING", Sky, 0.20f, Ink),
            ThreadState.Waiting => new("WAITING", Indigo, 0.22f, Ink),
            ThreadState.Failed => new("FAILED", Red, 0.30f, Ink),
            ThreadState.Done => new("DONE", Green, 0.24f, Ink),
            ThreadState.Stopped => new("STOPPED", Gray, 0.10f, SoftInk),
            _ => new("IDLE", Gray, 0, SoftInk),
        };

        // Continuous motion would keep the Logi service busy, so active states move in short bursts with rests between.
        private const Double WorkCycle = 5, WorkSweep = 1.6, WaitCycle = 6, WaitBreath = 2.4, BeatLength = 0.7;

        // Demo setting. True keeps active states moving all the time, which costs about 30% of one CPU core
        // for each moving key. False moves them in bursts, at about a third of that.
        public static readonly Boolean Continuous = true;

        // How often the key should be redrawn right now. 0 means the picture is not changing.
        public static Int32 FramesPerSecond(ThreadState state, Motion m)
        {
            if (m.SinceChange < 1.3 || m.SincePress < 0.35)
            {
                return 15;
            }
            if (Continuous)
            {
                return state is ThreadState.Running or ThreadState.Starting or ThreadState.NeedsYou ? 15
                    : state == ThreadState.Waiting ? 10 : 0;
            }
            return state switch
            {
                ThreadState.Running => m.Time % WorkCycle < WorkSweep ? 12 : 0,
                ThreadState.Starting => 6,
                ThreadState.Waiting => m.Time % WaitCycle < WaitBreath ? 6 : 0,
                ThreadState.NeedsYou => m.Time % BeatCycle(m) < BeatLength ? 12 : 0,
                _ => 0,
            };
        }

        // The beat is frequent when a request arrives and slows down if it is left unanswered.
        private static Double BeatCycle(Motion m) => Continuous || m.SinceChange < 20 ? 2.2 : 6;

        public static Byte[] Thread(Int32 pixels, ThreadView thread, Motion m) => Render(pixels, c =>
        {
            if (thread.State == ThreadState.NeedsYou)
            {
                DrawNeedsYou(c, thread, m);
            }
            else
            {
                DrawThread(c, thread, m);
            }
            DrawPress(c, m);
        });

        public static Byte[] PullRequest(Int32 pixels, PullRequestView pr, Motion m) => Render(pixels, c =>
        {
            var (label, color) = pr.State switch
            {
                "open" => ("OPEN", Green),
                "draft" => ("DRAFT", Gray),
                "merged" => ("MERGED", Purple),
                "closed" => ("CLOSED", Red),
                _ => ("UNKNOWN", Gray),
            };
            c.Clear(Background);
            DrawAura(c, color, 0.2f);
            DrawRing(c, color.WithAlpha(140));
            c.Save();
            c.Translate(18, 19);
            c.Scale(1.35f);
            c.Translate(-4.5f, -4.6f);
            DrawPullRequestIcon(c, 0, 0, color);
            c.Restore();
            Text(c, label, 29, 22.8f, Bold, 10, color, 0.7f);
            DrawTitle(c, Subject(pr.Title), Ink, false);
            Text(c, $"#{pr.Number}", Pad, FooterBaseline, Regular, 10.5f, Dim);
            DrawPress(c, m);
        });

        // "feat(content): return frames" is shown as "return frames". The type prefix would use a whole line.
        private static String Subject(String title)
        {
            var match = System.Text.RegularExpressions.Regex.Match(title ?? "", @"^[a-z]+(\([^)]*\))?!?:\s+(?<rest>\S.*)$");
            return match.Success ? match.Groups["rest"].Value : title ?? "";
        }

        public static Byte[] Back(Int32 pixels, String title, Motion m) => Render(pixels, c =>
        {
            c.Clear(Background);
            DrawRing(c, Ink.WithAlpha(70));
            using var arrow = Stroke(Ink, 4.2f);
            using var path = new SKPath();
            path.MoveTo(75, 43);
            path.LineTo(42, 43);
            path.MoveTo(54, 31);
            path.LineTo(42, 43);
            path.LineTo(54, 55);
            c.DrawPath(path, arrow);
            Text(c, "Back", Side / 2, 79, Semibold, 17, Ink, 0, SKTextAlign.Center);
            using var p = Paint(Regular, 10.5f, Dim);
            Text(c, Ellipsize(title ?? "", p, Side - 2 * Pad), Side / 2, 97, Regular, 10.5f, Dim, 0, SKTextAlign.Center);
            DrawPress(c, m);
        });

        public static Byte[] NewThread(Int32 pixels, String hint, Motion m) => Render(pixels, c =>
        {
            c.Clear(Background);
            DrawAura(c, Blue, 0.16f);
            DrawRing(c, Blue.WithAlpha(120));
            using var plus = Stroke(Blue, 4.2f);
            c.DrawLine(Side / 2 - 13, 42, Side / 2 + 13, 42, plus);
            c.DrawLine(Side / 2, 29, Side / 2, 55, plus);
            Text(c, "New thread", Side / 2, 79, Semibold, 15.5f, Ink, 0, SKTextAlign.Center);
            Text(c, hint, Side / 2, 96, Regular, 10.5f, Dim, 0, SKTextAlign.Center);
            DrawPress(c, m);
        });

        // Shown on every key while the user picks a place for the New thread key.
        public static Byte[] MoveHere(Int32 pixels, Boolean current) => Render(pixels, c =>
        {
            c.Clear(Background);
            using var dash = SKPathEffect.CreateDash(new[] { 7f, 7f }, 0);
            DrawRing(c, Blue.WithAlpha(current ? (Byte)255 : (Byte)150), current ? null : dash);
            Text(c, current ? "Keep here" : "Move here", Side / 2, 57, Semibold, 15.5f, current ? Blue : Ink, 0, SKTextAlign.Center);
            Text(c, "New thread", Side / 2, 75, Regular, 10.5f, Dim, 0, SKTextAlign.Center);
        });

        // The key that opens the folder. The service draws the folder's name under it.
        public static Byte[] FolderIcon(Int32 pixels) => Render(pixels, c =>
        {
            c.Clear(SKColors.Black);
            var colors = new[] { Amber, Blue, Green };
            for (var i = 0; i < 3; i++)
            {
                using var fill = Fill(colors[i]);
                using var line = Stroke(Ink, 8);
                c.DrawCircle(24, 30 + i * 28, 7, fill);
                c.DrawLine(46, 30 + i * 28, 94, 30 + i * 28, line);
            }
        });

        // The first key when there is no thread to show.
        public static Byte[] Status(Int32 pixels, Connection connection, Motion m) => Render(pixels, c =>
        {
            c.Clear(Background);
            var (title, hint, color) = connection switch
            {
                Connection.SignedOut => ("Sign in", "Press to connect", Blue),
                Connection.Offline => ("T3 is offline", "Open T3 Code", Gray),
                Connection.Connecting => ("Connecting", "", Sky),
                _ => ("All clear", "No active threads", Green),
            };
            DrawAura(c, color, 0.16f);
            DrawRing(c, color.WithAlpha(90));
            using var line = Stroke(color, 2.6f);
            const Single x = Side / 2, y = 38;
            switch (connection)
            {
                case Connection.SignedOut:
                    c.DrawArc(new SKRect(x - 6.5f, y - 13, x + 6.5f, y + 2), 180, 180, false, line);
                    using (var fill = Fill(color))
                    {
                        c.DrawRoundRect(new SKRect(x - 10.5f, y - 4, x + 10.5f, y + 12), 3.5f, 3.5f, fill);
                    }
                    break;
                case Connection.Offline:
                    c.DrawCircle(x, y, 11, line);
                    c.DrawLine(x - 7.8f, y + 7.8f, x + 7.8f, y - 7.8f, line);
                    break;
                case Connection.Connecting:
                    c.DrawArc(new SKRect(x - 11, y - 11, x + 11, y + 11), (Single)(m.Time * 300 % 360), 270, false, line);
                    break;
                default:
                    c.DrawCircle(x, y, 11, line);
                    using (var check = new SKPath())
                    {
                        check.MoveTo(x - 5.2f, y + 0.4f);
                        check.LineTo(x - 1.4f, y + 4.2f);
                        check.LineTo(x + 5.6f, y - 3.8f);
                        c.DrawPath(check, line);
                    }
                    break;
            }
            Text(c, title, x, 74, Semibold, 15.5f, Ink, 0, SKTextAlign.Center);
            Text(c, hint, x, 91, Regular, 10.5f, Dim, 0, SKTextAlign.Center);
            DrawPress(c, m);
        });

        public static Byte[] Blank(Int32 pixels) => Render(pixels, c => c.Clear(SKColors.Black));

        private static Byte[] Render(Int32 pixels, Action<SKCanvas> draw)
        {
            lock (Gate)
            {
                using var bitmap = new SKBitmap(new SKImageInfo(pixels, pixels, SKColorType.Rgba8888, SKAlphaType.Opaque));
                using var canvas = new SKCanvas(bitmap);
                canvas.Scale(pixels / Side);
                draw(canvas);
                canvas.Flush();
                // Lossless, with light compression. Stronger compression costs more time than it saves.
                using var pixmap = bitmap.PeekPixels();
                using var data = pixmap.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.NoFilters, 1));
                return data.ToArray();
            }
        }

        private static void DrawThread(SKCanvas c, ThreadView t, Motion m)
        {
            var look = LookOf(t.State);
            var e = (Single)Math.Min(m.SinceChange, 100);
            var time = (Single)m.Time;
            c.Clear(Background);

            var breath = Continuous ? 0.5f + 0.5f * MathF.Sin(time * MathF.Tau / 3.2f) : Bump((Single)(m.Time % WaitCycle / WaitBreath));
            DrawAura(c, look.Color, t.State == ThreadState.Waiting ? look.Aura * (0.5f + 0.8f * breath) : look.Aura);

            // A wash of the state color marks the moment a thread changes state.
            var washTime = t.State is ThreadState.Done or ThreadState.Failed ? 1.0f : 0.5f;
            if (e < washTime)
            {
                var k = 1 - e / washTime;
                using var wash = Fill(look.Color.WithAlpha((Byte)(120 * k * k)));
                c.DrawRect(0, 0, Side, Side, wash);
            }

            switch (t.State)
            {
                case ThreadState.Running:
                    DrawRing(c, look.Color.WithAlpha(60));
                    var lap = (Single)(m.Time % WorkCycle / WorkSweep);
                    if (Continuous)
                    {
                        DrawComet(c, look.Color, time / 2.6f, 1);
                    }
                    else if (lap < 1)
                    {
                        // One lap that starts and ends at the state icon, fading in and out.
                        DrawComet(c, look.Color, 0.61f + lap, Math.Min(1, Math.Min(lap, 1 - lap) / 0.12f));
                    }
                    break;
                case ThreadState.Starting:
                    using (var dash = SKPathEffect.CreateDash(new[] { 7f, 7f }, -time * 16 % 14))
                    {
                        DrawRing(c, look.Color.WithAlpha(190), dash);
                    }
                    break;
                case ThreadState.Waiting:
                    DrawRing(c, look.Color.WithAlpha((Byte)(70 + 170 * breath)));
                    break;
                case ThreadState.Done:
                    // The ring closes once, like a progress circle reaching 100%.
                    DrawRing(c, look.Color.WithAlpha(60));
                    DrawRing(c, look.Color.WithAlpha(235), null, EaseOut(e / 0.7f));
                    break;
                case ThreadState.Failed:
                    DrawRing(c, look.Color.WithAlpha(235));
                    break;
                case ThreadState.Stopped:
                    DrawRing(c, look.Color.WithAlpha(120));
                    break;
                default:
                    DrawRing(c, look.Color.WithAlpha(56));
                    break;
            }

            c.Save();
            if (t.State == ThreadState.Failed && e < 0.6f)
            {
                c.Translate(5 * MathF.Sin(e * MathF.Tau * 6) * (1 - e / 0.6f), 0);
            }
            c.Save();
            if (t.State == ThreadState.Done && e < 0.5f)
            {
                var s = 1 + 0.9f * (1 - EaseOutBack(e / 0.5f));
                c.Scale(s, s, 18, 19);
            }
            DrawGlyph(c, t.State, look.Color, time, Continuous || t.State != ThreadState.Running || m.Time % WorkCycle < WorkSweep);
            c.Restore();
            Text(c, look.Label, 29, 22.8f, Bold, 10, look.Color, 0.7f);
            DrawTitle(c, t.Title, look.Title, true);
            DrawFooter(c, t, Dim, look.Title);
            c.Restore();
        }

        private static void DrawNeedsYou(SKCanvas c, ThreadView t, Motion m)
        {
            var e = (Single)Math.Min(m.SinceChange, 100);
            c.Clear(Background);
            c.Save();
            if (e < 0.4f)
            {
                // The fill spreads out from the icon when the request arrives.
                using var reveal = new SKPath();
                reveal.AddCircle(18, 19, 8 + 160 * EaseOut(e / 0.4f));
                c.ClipPath(reveal, SKClipOperation.Intersect, true);
            }
            using (var fill = new SKPaint { IsAntialias = true })
            {
                fill.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, Side),
                    new[] { new SKColor(255, 196, 64), new SKColor(255, 150, 26) }, null, SKShaderTileMode.Clamp);
                c.DrawRect(0, 0, Side, Side, fill);
            }

            // Two quick beats, then a rest. A steady blink would be harder to ignore than it needs to be.
            var x = (Single)(m.Time % BeatCycle(m));
            var beat = Bump(x / 0.3f) + 0.7f * Bump((x - 0.36f) / 0.3f);
            using (var flash = Fill(SKColors.White.WithAlpha((Byte)(70 * beat))))
            {
                c.DrawRect(0, 0, Side, Side, flash);
            }
            DrawRing(c, SKColors.White.WithAlpha((Byte)(70 + 185 * Math.Min(1, beat))), null, 1, 2.6f);

            using (var ink = Fill(DarkInk))
            using (var bubble = new SKPath())
            {
                bubble.AddRoundRect(new SKRect(10.5f, 12, 25.5f, 23.5f), 3.6f, 3.6f);
                bubble.MoveTo(13, 22);
                bubble.LineTo(12.2f, 27.2f);
                bubble.LineTo(18, 23);
                bubble.Close();
                c.DrawPath(bubble, ink);
                using var dot = Fill(Amber);
                for (var i = 0; i < 3; i++)
                {
                    c.DrawCircle(14 + i * 4, 17.75f, 1.25f, dot);
                }
            }
            Text(c, "NEEDS YOU", 29, 22.8f, Bold, 10, DarkInk, 0.7f);
            DrawTitle(c, t.Title, DarkInk, true);
            DrawFooter(c, t, DarkInk.WithAlpha(185), DarkInk);
            c.Restore();
        }

        private static void DrawPress(SKCanvas c, Motion m)
        {
            if (m.SincePress < 0.3)
            {
                var k = 1 - (Single)m.SincePress / 0.3f;
                using var flash = Fill(SKColors.White.WithAlpha((Byte)(70 * k)));
                c.DrawRect(0, 0, Side, Side, flash);
                DrawRing(c, SKColors.White.WithAlpha((Byte)(255 * k)));
            }
        }

        private static void DrawAura(SKCanvas c, SKColor color, Single strength)
        {
            if (strength <= 0)
            {
                return;
            }
            using var p = new SKPaint { IsAntialias = true };
            p.Shader = SKShader.CreateRadialGradient(new SKPoint(8, 4), 128,
                new[] { color.WithAlpha((Byte)(255 * Math.Min(1, strength))), color.WithAlpha(0) }, null, SKShaderTileMode.Clamp);
            c.DrawRect(0, 0, Side, Side, p);
        }

        private static SKPath RingPath()
        {
            var path = new SKPath();
            path.AddRoundRect(new SKRect(3, 3, Side - 3, Side - 3), 15, 15);
            return path;
        }

        private static void DrawRing(SKCanvas c, SKColor color, SKPathEffect effect = null, Single portion = 1, Single width = 2.2f)
        {
            using var ring = RingPath();
            using var p = Stroke(color, width);
            p.PathEffect = effect;
            if (portion >= 1)
            {
                c.DrawPath(ring, p);
                return;
            }
            using var measure = new SKPathMeasure(ring, true);
            using var part = new SKPath();
            measure.GetSegment(0, measure.Length * Math.Max(0, portion), part, true);
            c.DrawPath(part, p);
        }

        // A bright point with a fading tail that travels around the edge of the key.
        private static void DrawComet(SKCanvas c, SKColor color, Single turns, Single strength)
        {
            using var ring = RingPath();
            // The gradient ends by fading out, so the head is soft and has no hard edge.
            var colors = new[] { color.WithAlpha(0), color.WithAlpha(0), color.WithAlpha((Byte)(255 * strength)), Mix(color, SKColors.White, 0.75f).WithAlpha((Byte)(255 * strength)), color.WithAlpha(0) };
            var stops = new[] { 0f, 0.42f, 0.88f, 0.95f, 1f };
            var spin = SKMatrix.CreateRotationDegrees(turns % 1 * 360, Side / 2, Side / 2);
            using var shader = SKShader.CreateSweepGradient(new SKPoint(Side / 2, Side / 2), colors, stops, SKShaderTileMode.Clamp, 0, 360, spin);
            using var glow = Stroke(SKColors.White.WithAlpha(170), 5);
            glow.StrokeCap = SKStrokeCap.Butt;
            glow.Shader = shader;
            glow.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.4f);
            c.DrawPath(ring, glow);
            using var p = Stroke(SKColors.White, 2.8f);
            p.StrokeCap = SKStrokeCap.Butt;
            p.Shader = shader;
            c.DrawPath(ring, p);
        }

        // Each state has its own shape, so state never depends on color alone.
        private static void DrawGlyph(SKCanvas c, ThreadState state, SKColor color, Single time, Boolean moving)
        {
            const Single x = 18, y = 19;
            using var fill = Fill(color);
            using var line = Stroke(color, 1.9f);
            using var cut = Stroke(Background, 2.1f);
            switch (state)
            {
                case ThreadState.Running:
                    for (var i = 0; i < 3; i++)
                    {
                        var wave = moving ? Bump((time / 0.8f - i * 0.16f) % 1 / 0.55f) : 0;
                        fill.Color = color.WithAlpha((Byte)(150 + 105 * wave));
                        c.DrawCircle(x - 5.6f + i * 5.6f, y - 2.6f * wave + 1, 2.2f, fill);
                    }
                    break;
                case ThreadState.Starting:
                    for (var i = 0; i < 8; i++)
                    {
                        var age = ((time * 1.25f - i / 8f) % 1 + 1) % 1;
                        fill.Color = color.WithAlpha((Byte)(60 + 195 * (1 - age) * (1 - age)));
                        var a = i / 8f * MathF.Tau - MathF.PI / 2;
                        c.DrawCircle(x + 6 * MathF.Cos(a), y + 6 * MathF.Sin(a), 1.35f, fill);
                    }
                    break;
                case ThreadState.Waiting:
                    c.DrawCircle(x, y, 6.2f, line);
                    c.DrawLine(x, y, x, y - 3.6f, line);
                    var hand = time / 6 * MathF.Tau;
                    c.DrawLine(x, y, x + 3.1f * MathF.Sin(hand), y - 3.1f * MathF.Cos(hand), line);
                    break;
                case ThreadState.Failed:
                    using (var triangle = new SKPath())
                    {
                        triangle.MoveTo(x, y - 6.4f);
                        triangle.LineTo(x + 7, y + 5.4f);
                        triangle.LineTo(x - 7, y + 5.4f);
                        triangle.Close();
                        fill.Style = SKPaintStyle.StrokeAndFill;
                        fill.StrokeWidth = 2.4f;
                        fill.StrokeJoin = SKStrokeJoin.Round;
                        c.DrawPath(triangle, fill);
                    }
                    c.DrawLine(x, y - 2.6f, x, y + 1.4f, cut);
                    using (var dot = Fill(Background))
                    {
                        c.DrawCircle(x, y + 4.2f, 1.15f, dot);
                    }
                    break;
                case ThreadState.Done:
                    c.DrawCircle(x, y, 7, fill);
                    using (var check = new SKPath())
                    {
                        check.MoveTo(x - 3.4f, y + 0.2f);
                        check.LineTo(x - 0.9f, y + 2.8f);
                        check.LineTo(x + 3.7f, y - 2.6f);
                        c.DrawPath(check, cut);
                    }
                    break;
                case ThreadState.Stopped:
                    c.DrawRoundRect(new SKRect(x - 5.5f, y - 5.5f, x + 5.5f, y + 5.5f), 2.6f, 2.6f, fill);
                    break;
                default:
                    c.DrawCircle(x, y, 5.4f, line);
                    break;
            }
        }

        private static void DrawFooter(SKCanvas c, ThreadView t, SKColor color, SKColor chipColor)
        {
            var right = Side - Pad;
            if (t.PullRequestCount > 0)
            {
                var count = t.PullRequestCount.ToString();
                using var p = Paint(Bold, 10.5f, chipColor);
                var width = p.MeasureText(count);
                c.DrawText(count, right - width, FooterBaseline, p);
                right -= width + 12;
                DrawPullRequestIcon(c, right, 95, chipColor);
                right -= 6;
            }
            using var project = Paint(Regular, 10.5f, color);
            c.DrawText(Ellipsize(t.Project ?? "", project, right - Pad), Pad, FooterBaseline, project);
        }

        // 9 units wide and tall, from the top left corner given.
        private static void DrawPullRequestIcon(SKCanvas c, Single x, Single y, SKColor color)
        {
            using var p = Stroke(color, 1.25f);
            c.DrawCircle(x + 1.8f, y + 1.8f, 1.5f, p);
            c.DrawCircle(x + 1.8f, y + 7.4f, 1.5f, p);
            c.DrawLine(x + 1.8f, y + 3.3f, x + 1.8f, y + 5.9f, p);
            c.DrawCircle(x + 7.2f, y + 7.4f, 1.5f, p);
            using var hook = new SKPath();
            hook.MoveTo(x + 7.2f, y + 5.9f);
            hook.LineTo(x + 7.2f, y + 3.6f);
            hook.QuadTo(x + 7.2f, y + 1.8f, x + 5.0f, y + 1.8f);
            c.DrawPath(hook, p);
        }

        // The largest size that shows the whole title is used. Only the smallest size cuts a title short.
        private static void DrawTitle(SKCanvas c, String title, SKColor color, Boolean allowLarge)
        {
            var width = Side - 2 * Pad;
            var sizes = new (Single Size, Single LineHeight, Int32 Lines)[] { (21, 23, 2), (17, 19.5f, 3), (15, 17.5f, 3) };
            for (var i = allowLarge ? 0 : 1; i < sizes.Length; i++)
            {
                var (size, lineHeight, max) = sizes[i];
                var last = i == sizes.Length - 1;
                using var p = Paint(Semibold, size, color);
                var lines = Wrap(title, p, width, last);
                if (lines == null || (lines.Count > max && !last))
                {
                    continue;
                }
                if (lines.Count > max)
                {
                    var rest = "";
                    foreach (var part in lines.GetRange(max - 1, lines.Count - max + 1))
                    {
                        rest += rest == "" || rest[^1] is '-' or '/' or '_' ? part : " " + part;
                    }
                    lines = lines.GetRange(0, max - 1);
                    lines.Add(Ellipsize(rest, p, width, true));
                }
                var top = TitleTop + (TitleBottom - TitleTop - lines.Count * lineHeight) / 2;
                for (var n = 0; n < lines.Count; n++)
                {
                    c.DrawText(lines[n], Pad, top + n * lineHeight + (lineHeight + size * 0.7f) / 2, p);
                }
                return;
            }
        }

        // Returns null when a word is too long for a line and breakWords is false.
        // A word may also break after a hyphen, slash or underscore.
        private static List<String> Wrap(String text, SKPaint p, Single width, Boolean breakWords)
        {
            var lines = new List<String>();
            var line = "";
            foreach (var word in (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = System.Text.RegularExpressions.Regex.Split(word, @"(?<=\w[-/_])(?=\w)");
                for (var i = 0; i < parts.Length; i++)
                {
                    var joined = line == "" ? parts[i] : line + (i == 0 ? " " : "") + parts[i];
                    if (p.MeasureText(joined) <= width)
                    {
                        line = joined;
                        continue;
                    }
                    if (line != "")
                    {
                        lines.Add(line);
                    }
                    line = parts[i];
                    while (p.MeasureText(line) > width)
                    {
                        if (!breakWords)
                        {
                            return null;
                        }
                        var n = line.Length - 1;
                        while (n > 1 && p.MeasureText(line.Substring(0, n)) > width)
                        {
                            n--;
                        }
                        lines.Add(line.Substring(0, n));
                        line = line.Substring(n);
                    }
                }
            }
            if (line != "" || lines.Count == 0)
            {
                lines.Add(line);
            }
            return lines;
        }

        private static String Ellipsize(String text, SKPaint p, Single width, Boolean always = false)
        {
            if (!always && p.MeasureText(text) <= width)
            {
                return text;
            }
            var n = text.Length;
            while (n > 0 && p.MeasureText(text.Substring(0, n).TrimEnd() + "…") > width)
            {
                n--;
            }
            return text.Substring(0, n).TrimEnd() + "…";
        }

        private static void Text(SKCanvas c, String text, Single x, Single baseline, SKTypeface face, Single size, SKColor color,
            Single tracking = 0, SKTextAlign align = SKTextAlign.Left)
        {
            using var p = Paint(face, size, color);
            if (tracking == 0)
            {
                p.TextAlign = align;
                c.DrawText(text, x, baseline, p);
                return;
            }
            foreach (var ch in text)
            {
                var s = ch.ToString();
                c.DrawText(s, x, baseline, p);
                x += p.MeasureText(s) + tracking;
            }
        }

        private static SKPaint Paint(SKTypeface face, Single size, SKColor color) =>
            new() { Typeface = face, TextSize = size, Color = color, IsAntialias = true, SubpixelText = true };

        private static SKPaint Fill(SKColor color) => new() { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };

        private static SKPaint Stroke(SKColor color, Single width) => new()
        {
            Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round,
        };

        private static SKColor Mix(SKColor a, SKColor b, Single t) =>
            new((Byte)(a.Red + (b.Red - a.Red) * t), (Byte)(a.Green + (b.Green - a.Green) * t), (Byte)(a.Blue + (b.Blue - a.Blue) * t));

        private static Single Bump(Single x) => x <= 0 || x >= 1 ? 0 : MathF.Pow(MathF.Sin(MathF.PI * x), 2);

        private static Single EaseOut(Single x) => 1 - MathF.Pow(1 - Math.Clamp(x, 0, 1), 3);

        private static Single EaseOutBack(Single x)
        {
            x = Math.Clamp(x, 0, 1) - 1;
            return 1 + 2.7f * x * x * x + 1.7f * x * x;
        }
    }
}
