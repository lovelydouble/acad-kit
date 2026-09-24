using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace TSY.XX.CADPlugs.Infrastructure.CAD
{
    /// <summary>
    /// 事务与文档锁基础设施。共享层所有写 / 读 / 交互操作统一经此执行，
    /// 避免业务层产生事务嵌套与重复加锁。
    /// </summary>
    public static class CadTransaction
    {
        /// <summary>
        /// 获取文档锁：文档为 null（如侧数据库）时不加锁；否则调用 LockDocument()。
        /// 说明：LockDocument() 可重入且引用计数，命令执行期间已持有锁时重复加锁无害，
        /// 且此版本 AutoCAD 公开 API 无 IsLocked 可预判锁状态，故一律直接加锁。
        /// </summary>
        /// <param name="doc">目标文档；可为 null（如侧数据库场景）</param>
        /// <returns>锁句柄；doc 为 null 时返回 null</returns>
        public static DocumentLock AutoLock(Document doc)
        {
            if (doc == null)
                return null;
            return doc.LockDocument();
        }

        /// <summary>
        /// 根据数据库查找其所属文档；若数据库未挂在文档管理器下（如侧数据库）返回 null。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <returns>所属文档；找不到返回 null</returns>
        public static Document DocumentOf(Database db)
        {
            if (db == null)
                return null;

            foreach (Document doc in Application.DocumentManager)
            {
                if (doc.Database == db)
                    return doc;
            }
            return null;
        }

        /// <summary>
        /// 写操作模板：自动加锁 + 自开事务 + 提交，统一管理锁与事务生命周期。
        /// </summary>
        /// <typeparam name="T">返回值类型</typeparam>
        /// <param name="db">执行事务的数据库（不能为 null）</param>
        /// <param name="doc">所属文档；可为 null（侧数据库不锁）</param>
        /// <param name="action">事务内执行的操作</param>
        /// <returns>操作返回值</returns>
        /// <exception cref="ArgumentNullException">db 或 action 为 null 时抛出</exception>
        public static T Run<T>(Database db, Document doc, Func<Transaction, T> action)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            DocumentLock docLock = AutoLock(doc);
            using (docLock)
            {
                using (Transaction trans = db.TransactionManager.StartTransaction())
                {
                    T result = action(trans);
                    trans.Commit();
                    return result;
                }
            }
        }

        /// <summary>
        /// 写操作模板（无返回值版本）。
        /// </summary>
        /// <param name="db">执行事务的数据库（不能为 null）</param>
        /// <param name="doc">所属文档；可为 null</param>
        /// <param name="action">事务内执行的操作</param>
        /// <exception cref="ArgumentNullException">db 或 action 为 null 时抛出</exception>
        public static void Run(Database db, Document doc, Action<Transaction> action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));
            Run<object>(db, doc, t => { action(t); return null; });
        }

        /// <summary>
        /// 读操作模板：复用当前顶层事务，没有才自开轻量只读事务；只读、不提交、不加锁。
        /// </summary>
        /// <typeparam name="T">返回值类型</typeparam>
        /// <param name="db">数据库（不能为 null）</param>
        /// <param name="action">事务内执行的操作</param>
        /// <returns>操作返回值</returns>
        /// <exception cref="ArgumentNullException">db 或 action 为 null 时抛出</exception>
        public static T Read<T>(Database db, Func<Transaction, T> action)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            Transaction trans = db.TransactionManager.TopTransaction;
            bool owned = trans == null;
            if (owned)
                trans = db.TransactionManager.StartOpenCloseTransaction();
            try
            {
                return action(trans);
            }
            finally
            {
                if (owned)
                    trans.Dispose();
            }
        }

        /// <summary>
        /// 交互操作模板：交互依赖 Editor，必须强制加锁；自动开启事务并提交。
        /// </summary>
        /// <typeparam name="T">返回值类型</typeparam>
        /// <param name="doc">文档（不能为 null，交互场景必须有文档）</param>
        /// <param name="action">事务内执行的操作</param>
        /// <returns>操作返回值</returns>
        /// <exception cref="ArgumentNullException">doc 或 action 为 null 时抛出</exception>
        public static T RunInteractive<T>(Document doc, Func<Transaction, T> action)
        {
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            using (DocumentLock docLock = doc.LockDocument())
            {
                using (Transaction trans = doc.Database.TransactionManager.StartTransaction())
                {
                    T result = action(trans);
                    trans.Commit();
                    return result;
                }
            }
        }

        /// <summary>
        /// 交互操作模板（无返回值版本）。
        /// </summary>
        /// <param name="doc">文档（不能为 null）</param>
        /// <param name="action">事务内执行的操作</param>
        /// <exception cref="ArgumentNullException">doc 或 action 为 null 时抛出</exception>
        public static void RunInteractive(Document doc, Action<Transaction> action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));
            RunInteractive<object>(doc, t => { action(t); return null; });
        }
    }
}
