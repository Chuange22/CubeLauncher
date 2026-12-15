using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CubeLauncher.App.Views;

/// <summary>
/// 全局平滑滚动：把滚轮的“一格一跳”换成带惯性和轻微回弹的弹簧动画。
///
/// 做法是在窗口隧道阶段截住滚轮事件，找到指针下最内层还能滚的 <see cref="ScrollViewer"/>，
/// 记下目标位置，然后每帧用弹簧-阻尼模型把实际偏移追过去：
/// 刚度负责跟随速度，阻尼决定停下来的手感（阻尼偏小 → 到位时有一点点过头再回弹）。
/// 这样滑到底部也是“减速靠岸”，而不是硬生生撞停。
/// </summary>
public static class SmoothScroll
{
    /// <summary>一格滚轮滚动的像素。Windows 一格通常是 120 单位，这里按 96px 换算。</summary>
    private const double PixelsPerNotch = 96;

    /// <summary>弹簧刚度：越大跟手越紧、越“脆”。</summary>
    private const double Stiffness = 300;

    /// <summary>阻尼：越小回弹越明显。约 0.68 阻尼比，够有弹性又不晃。</summary>
    private const double Damping = 23.5;

    /// <summary>单次滚轮事件最多累计几格，防止甩得过猛。</summary>
    private const double MaxStep = 3;

    /// <summary>触控板/高精度滚轮给的是小数，太小的值直接忽略。</summary>
    private const double MinDelta = 0.001;

    private sealed class State
    {
        public double Target;
        public double Position;
        public double Velocity;
        public bool Active;
    }

    private static readonly Dictionary<ScrollViewer, State> States = new();
    private static DispatcherTimer? _timer;

    /// <summary>在窗口上注册一次，页面里所有 ScrollViewer 都会自动生效。</summary>
    public static void Attach(TopLevel root) =>
        root.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel,
            RoutingStrategies.Tunnel, handledEventsToo: true);

    private static void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not Visual root) return;

        var viewer = FindScrollable(e.Source as Visual, root);
        if (viewer is null) return; // 没有可滚的东西，交回系统处理

        var delta = Math.Clamp(e.Delta.Y, -MaxStep, MaxStep);
        if (Math.Abs(delta) < MinDelta) return;

        e.Handled = true; // 拦住默认的“瞬间跳一格”

        var maxOffset = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        var state = GetState(viewer);

        // 用户可能刚拖过滚动条或用键盘滚过，位置对不上就重新同步
        if (!state.Active && Math.Abs(viewer.Offset.Y - state.Position) > 1.5)
        {
            state.Position = viewer.Offset.Y;
            state.Target = state.Position;
            state.Velocity = 0;
        }

        // Delta.Y 为正代表向上滚（内容向上走 → 偏移变小），所以这里要减
        state.Target = Math.Clamp(state.Target - delta * PixelsPerNotch, 0, maxOffset);
        state.Position = Math.Clamp(state.Position, 0, maxOffset);
        state.Active = true;

        EnsureTimer();
    }

    private static State GetState(ScrollViewer viewer)
    {
        if (States.TryGetValue(viewer, out var state)) return state;
        state = new State { Position = viewer.Offset.Y, Target = viewer.Offset.Y };
        States[viewer] = state;
        viewer.DetachedFromVisualTree += (_, _) => States.Remove(viewer);
        return state;
    }

    /// <summary>从指针所在控件往上找最近一个“真的能滚”的 ScrollViewer（内层滚不动就交给外层）。</summary>
    private static ScrollViewer? FindScrollable(Visual? source, Visual root)
    {
        for (var v = source; v is not null; v = v.GetVisualParent())
        {
            if (v is ScrollViewer sv &&
                sv.Extent.Height > sv.Viewport.Height + 0.5 &&
                sv.Offset.Y >= -0.5)
            {
                return sv;
            }
            if (ReferenceEquals(v, root)) break;
        }
        return null;
    }

    private static void EnsureTimer()
    {
        // 注意：动画跑完会 Stop，但实例还留着，所以这里必须判断“是否在跑”，不能只看空不空
        if (_timer is null)
        {
            // Render 优先级：和界面重绘同一拍，动画不会慢半帧
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, Tick);
        }
        if (!_timer.IsEnabled) _timer.Start();
    }

    private static void Tick(object? sender, EventArgs e)
    {
        const double dt = 1.0 / 60.0;
        var alive = false;

        foreach (var (viewer, state) in States)
        {
            if (!state.Active) continue;

            // 半隐式欧拉：先更新速度再更新位置，数值上更稳
            var accel = Stiffness * (state.Target - state.Position) - Damping * state.Velocity;
            state.Velocity += accel * dt;
            state.Position += state.Velocity * dt;

            if (Math.Abs(state.Target - state.Position) < 0.4 && Math.Abs(state.Velocity) < 10)
            {
                // 收敛：直接对齐目标并停表，避免最后几像素磨蹭
                state.Position = state.Target;
                state.Velocity = 0;
                state.Active = false;
            }
            else
            {
                alive = true;
            }

            var maxOffset = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
            var y = Math.Clamp(state.Position, 0, maxOffset);
            if (Math.Abs(viewer.Offset.Y - y) > 0.01)
                viewer.Offset = new Vector(viewer.Offset.X, y);
        }

        if (!alive) _timer?.Stop();
    }
}
