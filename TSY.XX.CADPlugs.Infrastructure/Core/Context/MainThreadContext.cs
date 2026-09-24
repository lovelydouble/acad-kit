using Autodesk.AutoCAD.ApplicationServices;
using System;
using System.Threading;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;

namespace TSY.XX.CADPlugs.Infrastructure.Core
{
    /// <summary>
    /// 主线程上下文辅助类（双备选方案，确保任意 AutoCAD 环境兼容）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>判断当前线程是否为主线程</item>
    ///   <item>提供 Invoke/InvokeSync 方法将操作切换到主线程执行</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>优先 Control.Invoke</b>：从主窗口句柄获取 Control，调用 Control.Invoke，兼容大多数环境</item>
    ///   <item><b>备选 SynchronizationContext</b>：若 Control 获取失败，回退到 SynchronizationContext（若存在）</item>
    ///   <item><b>基于线程 ID 判断</b>：简单可靠，无需额外同步开销</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 在框架启动时捕获主线程上下文（由 Bootstrapper 自动调用）
    /// MainThreadContext.Capture();
    /// 
    /// // 在后台线程中切换到主线程执行操作
    /// MainThreadContext.Invoke(() => {
    ///     // 此代码在 AutoCAD 主线程执行，可安全调用 CAD API
    /// });
    /// </code>
    /// </summary>
    internal static class MainThreadContext
    {
        private static int _mainThreadId;                 // 主线程的托管线程 ID
        private static Control _mainControl;              // AutoCAD 主窗口的 Control 包装器
        private static SynchronizationContext _syncContext; // 备选同步上下文
        private static bool _useSyncContext = false;      // 是否使用备选方案

        /// <summary>
        /// 捕获主线程 ID，并尝试获取主窗口 Control。
        /// 若获取失败，则尝试使用 SynchronizationContext。
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// 当 Control 和 SynchronizationContext 均不可用时抛出
        /// </exception>
        public static void Capture()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;

            // ---- 方案1：尝试从主窗口句柄获取 Control ----
            try
            {
                _mainControl = Control.FromHandle(Application.MainWindow.Handle);
                if (_mainControl != null)
                {
                    _useSyncContext = false;
                    return;
                }
            }
            catch
            {
                // 忽略异常，继续尝试备选方案
            }

            // ---- 方案2：尝试使用 SynchronizationContext ----
            var ctx = SynchronizationContext.Current;
            if (ctx != null)
            {
                _syncContext = ctx;
                _useSyncContext = true;
                return;
            }

            // ---- 两种方案均失败 ----
            throw new InvalidOperationException(
                "无法获取主线程上下文。请确保在 AutoCAD 主线程调用 Init。");
        }

        /// <summary>
        /// 当前线程是否为主线程。
        /// </summary>
        public static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == _mainThreadId;

        /// <summary>
        /// 将操作切换到主线程执行（同步阻塞）。
        /// 若当前已在主线程则直接执行，否则通过优先方案切换。
        /// </summary>
        public static void Invoke(Action action)
        {
            if (action == null) return;

            if (IsMainThread)
            {
                action();
                return;
            }

            if (!_useSyncContext && _mainControl != null)
            {
                // ★ 主方案：使用 Control.Invoke
                // 显式转换为 Delegate 以避免重载歧义
                _mainControl.Invoke((Delegate)action);
            }
            else if (_useSyncContext && _syncContext != null)
            {
                // ★ 备选方案：使用 SynchronizationContext.Send（同步）
                _syncContext.Send(_ => action(), null);
            }
            else
            {
                // 理论上不会进入此分支，因为 Capture 已确保至少一种方案可用
                throw new InvalidOperationException("未捕获主线程上下文，请先调用 Capture()。");
            }
        }

        /// <summary>
        /// 将操作切换到主线程执行并返回结果（同步阻塞）。
        /// </summary>
        public static TResult InvokeSync<TResult>(Func<TResult> func)
        {
            if (func == null) return default(TResult);

            if (IsMainThread)
            {
                return func();
            }

            TResult result = default(TResult);

            if (!_useSyncContext && _mainControl != null)
            {
                // ★ 主方案：使用 Control.Invoke
                // 显式创建 Action 委托并转换为 Delegate
                _mainControl.Invoke((Delegate)((Action)(() => { result = func(); })));
            }
            else if (_useSyncContext && _syncContext != null)
            {
                // ★ 备选方案：使用 SynchronizationContext.Send
                _syncContext.Send(_ => { result = func(); }, null);
            }
            else
            {
                throw new InvalidOperationException("未捕获主线程上下文，请先调用 Capture()。");
            }

            return result;
        }
    }
}