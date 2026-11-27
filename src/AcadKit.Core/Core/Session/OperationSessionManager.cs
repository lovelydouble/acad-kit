using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace AcadKit.Core
{
    /// <summary>
    /// ★★★ 操作会话管理器（核心组件） ★★★
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>按 Database 指针（IntPtr）+ SessionId 隔离存储操作会话</item>
    ///   <item>支持堆栈（Stack），处理 AutoCAD 命令嵌套</item>
    ///   <item>通过 <see cref="HasSession"/> 判断是否为根命令</item>
    ///   <item>解决多文档环境下全局变量混乱、数据互相覆盖的问题</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>文档隔离</b>：Key 包含 Database 指针，不同图纸数据隔离</item>
    ///   <item><b>模块隔离</b>：Key 包含 SessionId，不同模块数据隔离</item>
    ///   <item><b>嵌套支持</b>：Value 为 Stack，支持命令嵌套</item>
    ///   <item><b>资源释放由调用者负责</b>：<see cref="PopSession"/> 只弹出不释放，由调用者通过 <see cref="IDisposable.Dispose"/> 释放</item>
    ///   <item><b>兜底清理</b>：文档销毁时由 <see cref="EndSession(Database)"/> 强制清理所有残留会话</item>
    ///   <item><b>零侵入</b>：与框架核心功能（缓存失效）完全解耦</item>
    /// </list>
    /// 
    /// <para><b>使用模板（推荐使用 <see langword="using"/> 自动释放）</b></para>
    /// <code>
    /// private const string SESSION_ID = "MyModule";
    /// 
    /// // 1. CommandWillStart 中压栈
    /// protected override void OnCommandWillStart(Database db, CommandWillStartArgs args)
    /// {
    ///     if (args.GlobalCommandName == "PASTECLIP")
    ///         OperationSessionManager.StartSession(db, SESSION_ID, new OperationContext());
    /// }
    /// 
    /// // 2. 中间事件中采集（只存 Handle）
    /// protected override void OnObjectAppended(Database db, ObjectAppendedArgs args)
    /// {
    ///     var ctx = OperationSessionManager.GetSession&lt;OperationContext&gt;(db, SESSION_ID);
    ///     if (ctx != null &amp;&amp; args.AppendedObject is Entity e)
    ///         ctx.AddEntity(e.Handle, e.GetType().Name);
    /// }
    /// 
    /// // 3. CommandEnded 中使用 using 自动释放
    /// protected override void OnCommandEnded(Database db, CommandEndedArgs args)
    /// {
    ///     if (!IsCollectCommand(args.GlobalCommandName)) return;
    ///     
    ///     using (var ctx = OperationSessionManager.PopSession(db, SESSION_ID) as OperationContext)
    ///     {
    ///         if (ctx == null) return;
    ///         if (OperationSessionManager.HasSession(db, SESSION_ID)) return; // 嵌套命令
    ///         
    ///         // ★ 执行业务逻辑
    ///         ProcessBusiness(ctx);
    ///     } // using 自动调用 ctx.Dispose()
    /// }
    /// </code>
    /// 
    /// <para><b>⚠️ 重要约束</b></para>
    /// <list type="bullet">
    ///   <item>每个模块必须使用独立的 <c>SESSION_ID</c> 常量，禁止共享</item>
    ///   <item>中间事件中只能调用 <see cref="GetSession{T}"/>，不能调用 <see cref="StartSession"/> 或 <see cref="PopSession"/></item>
    ///   <item><see cref="PopSession"/> 弹出的会话必须由调用者负责释放（建议使用 <see langword="using"/>）</item>
    ///   <item><see cref="EndSession(Database)"/> 由框架在文档销毁时自动调用，业务层无需手动调用</item>
    /// </list>
    /// </summary>
    public static class OperationSessionManager
    {
        /// <summary>
        /// 会话存储字典。
        /// <para><b>Key</b>：(Database 非托管指针, SessionId)</para>
        /// <para><b>Value</b>：Stack&lt;object&gt;，支持命令嵌套</para>
        /// </summary>
        private static readonly ConcurrentDictionary<(IntPtr Ptr, string SessionId), Stack<object>> _stacks =
            new ConcurrentDictionary<(IntPtr, string), Stack<object>>();

        /// <summary>
        /// 启动会话（压栈）。
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>根据 (Database指针, SessionId) 获取或创建 Stack</item>
        ///   <item>将会话对象压入栈顶</item>
        /// </list>
        /// </summary>
        /// <param name="db">当前数据库</param>
        /// <param name="sessionId">会话标识（建议使用模块名常量）</param>
        /// <param name="session">会话对象（建议实现 <see cref="IDisposable"/>，释放时由 EndSession/ClearAll 自动 Dispose；非 IDisposable 会话会被静默跳过释放）</param>
        /// <exception cref="ArgumentNullException">当 db、sessionId 或 session 为 null 时抛出</exception>
        public static void StartSession(Database db, string sessionId, object session)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrEmpty(sessionId)) throw new ArgumentNullException(nameof(sessionId));
            if (session == null) throw new ArgumentNullException(nameof(session));

            var key = (db.UnmanagedObject, sessionId);
            var stack = _stacks.GetOrAdd(key, _ => new Stack<object>());
            int depth;
            lock (stack)
            {
                stack.Push(session);
                depth = stack.Count;
            }

            FrameworkLogger.Verbose($"[OperationSessionManager] Push: {sessionId} (深度={depth})");
        }

        /// <summary>
        /// 获取栈顶会话（只读，不弹出）。
        /// 
        /// <para><b>用途</b>：在中间事件（如 <see cref="Events.CadEventType.ObjectAppended"/>）中向会话添加数据。</para>
        /// <para><b>⚠️ 警告</b>：此方法只能读取，不能修改栈结构。</para>
        /// </summary>
        /// <typeparam name="T">会话类型</typeparam>
        /// <param name="db">当前数据库</param>
        /// <param name="sessionId">会话标识</param>
        /// <returns>栈顶会话对象，若不存在或类型不匹配则返回 null</returns>
        public static T GetSession<T>(Database db, string sessionId) where T : class
        {
            if (db == null || db.IsDisposed) return null;
            if (string.IsNullOrEmpty(sessionId)) return null;

            var key = (db.UnmanagedObject, sessionId);
            if (_stacks.TryGetValue(key, out var stack))
            {
                lock (stack)
                {
                    if (stack.Count > 0) return stack.Peek() as T;
                }
            }
            return null;
        }

        /// <summary>
        /// 弹出栈顶会话。
        /// 
        /// <para><b>用途</b>：在 <see cref="Events.CommandEndedArgs"/> 中弹出当前命令的会话。</para>
        /// <para><b>⚠️ 警告</b></para>
        /// <list type="bullet">
        ///   <item>此方法只弹出，不自动释放资源</item>
        ///   <item>调用者必须负责释放会话对象（建议使用 <see langword="using"/>）</item>
        ///   <item>弹出后应调用 <see cref="HasSession"/> 判断是否为根命令</item>
        /// </list>
        /// 
        /// <para><b>使用示例</b></para>
        /// <code>
        /// using (var ctx = OperationSessionManager.PopSession(db, SESSION_ID) as OperationContext)
        /// {
        ///     if (ctx == null) return;
        ///     if (OperationSessionManager.HasSession(db, SESSION_ID)) return; // 嵌套命令
        ///     ProcessBusiness(ctx);
        /// }
        /// </code>
        /// </summary>
        /// <param name="db">当前数据库</param>
        /// <param name="sessionId">会话标识</param>
        /// <returns>被弹出的会话对象，若栈为空则返回 null</returns>
        public static object PopSession(Database db, string sessionId)
        {
            if (db == null || db.IsDisposed) return null;
            if (string.IsNullOrEmpty(sessionId)) return null;

            var key = (db.UnmanagedObject, sessionId);
            if (_stacks.TryGetValue(key, out var stack))
            {
                object session;
                int remaining;
                lock (stack)
                {
                    if (stack.Count == 0) return null;
                    session = stack.Pop();
                    remaining = stack.Count;
                }
                // ★ 不在此处 Dispose，由调用者负责释放
                if (remaining == 0)
                {
                    _stacks.TryRemove(key, out _);
                }
                FrameworkLogger.Verbose($"[OperationSessionManager] Pop: {sessionId} (剩余深度={remaining})");
                return session;
            }
            return null;
        }

        /// <summary>
        /// 检查指定会话栈是否还有会话（用于判断是否为根命令）。
        /// 
        /// <para><b>判断逻辑</b></para>
        /// <list type="bullet">
        ///   <item><see langword="true"/>：栈中还有会话，当前是嵌套命令，不应执行业务逻辑</item>
        ///   <item><see langword="false"/>：栈为空，当前是根命令，应执行业务逻辑</item>
        /// </list>
        /// </summary>
        /// <param name="db">当前数据库</param>
        /// <param name="sessionId">会话标识</param>
        /// <returns><see langword="true"/> 表示栈中还有会话（嵌套命令），<see langword="false"/> 表示栈为空（根命令）</returns>
        public static bool HasSession(Database db, string sessionId)
        {
            if (db == null || db.IsDisposed) return false;
            if (string.IsNullOrEmpty(sessionId)) return false;

            var key = (db.UnmanagedObject, sessionId);
            if (!_stacks.TryGetValue(key, out var stack)) return false;
            lock (stack) { return stack.Count > 0; }
        }

        /// <summary>
        /// 结束并清理指定文档的所有会话（文档销毁时调用）。
        /// 
        /// <para><b>用途</b>：由框架在 <see cref="Events.EventHub.OnDocumentToBeDestroyed"/> 中自动调用，业务层无需手动调用。</para>
        /// <para><b>执行逻辑</b>：遍历该文档的所有会话栈，逐个弹出并释放资源（调用 Dispose）。</para>
        /// </summary>
        /// <param name="db">当前数据库</param>
        public static void EndSession(Database db)
        {
            if (db == null || db.IsDisposed) return;

            var ptr = db.UnmanagedObject;
            var keysToRemove = new List<(IntPtr Ptr, string SessionId)>();

            foreach (var kv in _stacks)
            {
                if (kv.Key.Ptr == ptr)
                {
                    keysToRemove.Add(kv.Key);
                }
            }

            foreach (var key in keysToRemove)
            {
                if (_stacks.TryRemove(key, out var stack))
                {
                    lock (stack)
                    {
                        while (stack.Count > 0)
                        {
                            var session = stack.Pop();
                            (session as IDisposable)?.Dispose();
                        }
                    }
                    FrameworkLogger.Verbose($"[OperationSessionManager] EndSession: 清理 {key.SessionId}");
                }
            }
        }

        /// <summary>
        /// 清理所有会话（框架退出时调用）。
        /// 
        /// <para><b>用途</b>：由 <see cref="Bootstrapper.InfrastructureBootstrapper.Terminate"/> 在框架卸载时调用。</para>
        /// </summary>
        public static void ClearAll()
        {
            foreach (var kv in _stacks)
            {
                var stack = kv.Value;
                lock (stack)
                {
                    while (stack.Count > 0)
                    {
                        var session = stack.Pop();
                        (session as IDisposable)?.Dispose();
                    }
                }
            }
            _stacks.Clear();
            FrameworkLogger.Verbose("[OperationSessionManager] ClearAll: 清理所有会话");
        }
    }
}