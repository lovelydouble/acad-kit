using System;
using System.Collections.Generic;

namespace TSY.XX.CADPlugs.Infrastructure.Core
{
    /// <summary>
    /// 缓存条目实体，包装业务数据及其元数据。
    /// 每个 Database（图纸）在缓存中对应一个独立条目。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>持有业务数据对象（<typeparamref name="T"/>）</item>
    ///   <item>维护缓存运行时元数据：指针快照、世代号、脏标记、失效标记、LRU 节点引用</item>
    ///   <item>为 <see cref="CacheManager{T}"/> 提供高效访问和状态判断能力</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>隔离性</b>：每个 Database 指针独立持有数据，避免多文档污染</item>
    ///   <item><b>可见性</b>：使用 <see langword="volatile"/> 保证多线程下脏标记和失效标记的即时可见性</item>
    ///   <item><b>防指针复用</b>：通过 <see cref="Generation"/> 配合 <see cref="DatabaseRegistry"/> 彻底阻断 ABA 问题</item>
    ///   <item><b>轻量级</b>：仅存储必要元数据，不包含任何业务逻辑，保持 POCO 风格</item>
    /// </list>
    /// </summary>
    /// <typeparam name="T">业务数据类型</typeparam>
    public class CacheEntry<T>
    {
        /// <summary>
        /// 业务数据对象。
        /// </summary>
        public T Data { get; set; }

        /// <summary>
        /// 创建此条目时的 Database 非托管指针快照。
        /// 用于在 <see cref="CacheManager{T}.GetData"/> 中与当前指针比对，作为第一重验证。
        /// </summary>
        public IntPtr DatabasePointer { get; set; }

        /// <summary>
        /// 创建此条目时的 Database 世代号（Generation）。
        /// 与 <see cref="DatabasePointer"/> 配合，构成第二重验证，用于防御指针复用（ABA 问题）。
        /// 世代号由 <see cref="DatabaseRegistry"/> 统一维护。
        /// </summary>
        public int Generation { get; set; }

        /// <summary>
        /// LRU 链表节点引用，用于 <see cref="CacheManager{T}"/> 以 O(1) 时间复杂度将节点移到链表尾部。
        /// </summary>
        public LinkedListNode<IntPtr> LruNode { get; set; }

        // ============================================================
        // volatile 字段详细说明
        // ============================================================
        // 
        // 1. 什么是 volatile？
        //    volatile 关键字指示编译器和运行时：该字段可能被多个线程同时访问，
        //    不应进行指令重排序优化，且每次访问都应从主内存读取最新值。
        //
        // 2. 为什么在这里使用 volatile？
        //    a. IsDirty 和 IsStale 是高频访问的标志位，会被业务线程、中间件线程等
        //       多个线程同时读写。
        //    b. 不使用 volatile 可能导致"可见性"问题：一个线程修改了标志位，另一个线程
        //       可能由于 CPU 缓存或寄存器优化而看不到最新值，从而做出错误决策。
        //    c. 例如：一个线程刚写入 IsDirty=true，另一个线程若读到旧值（false）
        //       会误判无脏数据而跳过刷写，导致脏数据丢失。
        //    d. 使用 volatile 确保所有线程立即看到最新值，无需使用锁或内存屏障。
        //
        // 3. volatile 的保证：
        //    - 每次读取都从主内存获取，不会使用寄存器缓存值。
        //    - 每次写入都立即刷新到主内存。
        //    - 禁止编译器对 volatile 读写的指令重排序。
        //
        // 4. volatile 不能做什么？
        //    - 不能保证原子性（如复合操作仍需要锁或 Interlocked）。
        //    - 但对于简单的 bool 赋值和读取，volatile 已提供足够的安全性。
        //
        // 5. 性能优势：
        //    - 相比 lock 或 Monitor，volatile 没有任何锁开销，适合高频访问场景。
        //    - 在 ObjectModified 事件频繁触发时（每秒数百次），volatile 能显著提升性能。
        // ============================================================

        /// <summary>
        /// 脏标记后备字段，使用 <see langword="volatile"/> 保证多线程可见性。
        /// </summary>
        private volatile bool _isDirty;

        /// <summary>
        /// 脏标记：指示业务数据自上次持久化以来是否被修改。
        /// 
        /// <para><b>行为</b></para>
        /// <list type="bullet">
        ///   <item><see langword="true"/>：数据已变更，等待调用方在作用域内同步 Flush 落盘</item>
        ///   <item><see langword="false"/>：数据与 NOD 一致，无需刷写</item>
        /// </list>
        /// 
        /// <para><b>线程安全</b></para>
        /// 使用 <see langword="volatile"/> 保证多线程读取时获取最新值，无需加锁。
        /// </summary>
        public bool IsDirty
        {
            get => _isDirty;
            set => _isDirty = value;
        }

        /// <summary>
        /// 失效标记后备字段，使用 <see langword="volatile"/> 保证多线程可见性。
        /// </summary>
        private volatile bool _isStale;

        /// <summary>
        /// 失效标记：指示业务数据是否已过期，需要从 NOD 重新加载。
        /// 
        /// <para><b>触发条件</b></para>
        /// <list type="bullet">
        ///   <item>检测到图形对象修改（由 <see cref="Middlewares.CacheInvalidationMiddleware"/> 标记）</item>
        ///   <item>手动调用 <see cref="CacheManager{T}.Invalidate"/> 或 <see cref="NodCache.Invalidate{T}"/></item>
        /// </list>
        /// 
        /// <para><b>行为</b></para>
        /// <list type="bullet">
        ///   <item><see langword="true"/>：下次 <see cref="CacheManager{T}.GetData"/> 时会从 NOD 重新加载</item>
        ///   <item><see langword="false"/>：表示缓存有效，直接返回内存数据</item>
        /// </list>
        /// 
        /// <para><b>线程安全</b></para>
        /// 使用 <see langword="volatile"/> 保证多线程读取时获取最新值。
        /// </summary>
        public bool IsStale
        {
            get => _isStale;
            set => _isStale = value;
        }

        /// <summary>
        /// 版本号（预留字段）。
        /// 当前未使用，保留用于未来实现乐观并发控制。
        /// 初始值为 <see cref="DateTime.Now.Ticks"/>。
        /// </summary>
        public long Version { get; set; }

        /// <summary>
        /// 构造函数，固化当前 Database 指针和世代号。
        /// 
        /// <para><b>参数说明</b></para>
        /// <list type="bullet">
        ///   <item><paramref name="data"/>：业务数据对象</item>
        ///   <item><paramref name="dbPtr"/>：当前 Database 的非托管指针</item>
        ///   <item><paramref name="generation"/>：当前 Database 的世代号（由 <see cref="DatabaseRegistry"/> 提供）</item>
        /// </list>
        /// 
        /// <para><b>初始化状态</b></para>
        /// 脏标记和失效标记均初始化为 <see langword="false"/>，版本号设为当前时间戳。
        /// </summary>
        public CacheEntry(T data, IntPtr dbPtr, int generation)
        {
            Data = data;
            DatabasePointer = dbPtr;
            Generation = generation;
            _isDirty = false;
            _isStale = false;
            Version = DateTime.Now.Ticks;
        }
    }
}