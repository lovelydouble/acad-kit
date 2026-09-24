using Autodesk.AutoCAD.DatabaseServices;
using Crfsdi.Cabling.Model;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TSY.XX.CADPlugs.Infrastructure.Core;

namespace Crfsdi.Cabling.Service.Service.Cache
{
    /// <summary>
    /// 运行时缓存服务（统一处理 NodCache 和 EntityCache）
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>统一管理图纸级（NodCache）和实体级（EntityCache）数据的加载</item>
    ///   <item>自动调用 MapTo/MapToList 完成 DTO ↔ Model 转换</item>
    ///   <item>自动将转换后的 Model 存入 RuntimeCache（运行时缓存）</item>
    ///   <item>同时支持单个实体和实体集合两种粒度</item>
    ///   <item>实体级操作同时支持 <see cref="Entity"/> 和 <see cref="ObjectId"/> 两种参数形式</item>
    ///   <item>提供 GetOrCreate 方法，自动处理判空逻辑，避免用户重复判空</item>
    ///   <item><b>事务保证</b>：NodCache 的 AutoMapper 转换在独立事务中执行，确保 Handle 解析正常</item>
    ///   <item><b>持久化保证</b>：所有 NodCache 写操作（<see cref="SaveSingle(Database, TModel, string)"/>、
    ///     <see cref="SaveList(Database, List{TModel}, string)"/>、<see cref="ClearNodCache"/>）均为
    ///     "更新缓存 + 同步刷写 NOD"，在命令/撤销作用域内立即落盘，保证撤销一致性与数据不丢失；
    ///     不存在后台/延迟写入</item>
    /// </list>
    /// 
    /// <para><b>方法命名规则</b></para>
    /// <list type="bullet">
    ///   <item><b>GetSingle</b>：获取单个实体（可能返回 null）</item>
    ///   <item><b>GetOrCreateSingle</b>：获取或创建单个实体（保证返回非 null）</item>
    ///   <item><b>SaveSingle</b>：保存单个实体</item>
    ///   <item><b>GetList</b>：获取实体列表（保证返回非 null 空列表）</item>
    ///   <item><b>GetOrCreateList</b>：获取或创建实体列表（保证返回非 null）</item>
    ///   <item><b>SaveList</b>：保存实体列表</item>
    ///   <item><b>Clear</b>：清除数据</item>
    ///   <item><b>Refresh</b>：刷新缓存</item>
    ///   <item><b>HasData</b>：检查是否有数据</item>
    /// </list>
    /// 
    /// <para><b>数据流</b></para>
    /// <list type="bullet">
    ///   <item><b>NodCache 路径</b>：Database → NodCache → DTO → MapTo/MapToList → Model → RuntimeCache</item>
    ///   <item><b>EntityCache 路径</b>：Entity/ObjectId → EntityCache → DTO → MapTo/MapToList → Model → RuntimeCache</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // ========== NodCache（图纸级）==========
    /// 
    /// // 单个实体 - 需要判空
    /// var config = RuntimeCacheService&lt;ConfigDto, ConfigModel&gt;.GetSingle(db, "AppConfig");
    /// if (config == null) { config = new ConfigModel(); RuntimeCacheService&lt;ConfigDto, ConfigModel&gt;.SaveSingle(db, config, "AppConfig"); }
    /// 
    /// // 单个实体 - 无需判空（自动创建）
    /// var config = RuntimeCacheService&lt;ConfigDto, ConfigModel&gt;.GetOrCreateSingle(db, "AppConfig",
    ///     () => new ConfigModel { Theme = "Light" });
    /// 
    /// // 实体列表 - 永远非 null
    /// var beams = RuntimeCacheService&lt;BeamDto, BeamModel&gt;.GetList(db, "DBBeam");
    /// 
    /// // 实体列表 - 确保有数据
    /// var beams = RuntimeCacheService&lt;BeamDto, BeamModel&gt;.GetOrCreateList(db, "DBBeam",
    ///     () => new List&lt;BeamModel&gt; { new BeamModel { Name = "默认梁" } });
    /// 
    /// // ========== EntityCache（实体级）==========
    /// 
    /// // 单个实体（通过 Entity）
    /// var tag = RuntimeCacheService&lt;TagDto, TagModel&gt;.GetOrCreateSingle(entity, "EntityTag",
    ///     () => new TagModel { Tag = "Default" });
    /// 
    /// // 实体列表（通过 ObjectId）
    /// var tags = RuntimeCacheService&lt;TagDto, TagModel&gt;.GetOrCreateList(objectId, "EntityTagList",
    ///     () => new List&lt;TagModel&gt; { new TagModel { Tag = "Default" } });
    /// 
    /// // 保存
    /// RuntimeCacheService&lt;TagDto, TagModel&gt;.SaveSingle(entity, tag, "EntityTag");
    /// RuntimeCacheService&lt;TagDto, TagModel&gt;.SaveList(entity, tags, "EntityTagList");
    /// 
    /// // 清除
    /// RuntimeCacheService&lt;TagDto, TagModel&gt;.ClearEntityCache(entity, "EntityTag");
    /// </code>
    /// </summary>
    public static class RuntimeCacheService<TDto, TModel>
        where TDto : class, new()
        where TModel : class, new()
    {
        // ============================================================
        // 私有辅助方法
        // ============================================================

        /// <summary>
        /// 验证 Database 是否有效
        /// </summary>
        private static void ValidateDatabase(Database db)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
        }

        /// <summary>
        /// 验证 Entity 是否有效
        /// </summary>
        private static void ValidateEntity(Entity entity)
        {
            if (entity == null) throw new ArgumentNullException(nameof(entity));
        }

        /// <summary>
        /// 验证 ObjectId 是否有效
        /// </summary>
        private static void ValidateObjectId(ObjectId id)
        {
            if (id.IsNull || id.IsErased)
                throw new ArgumentException("ObjectId 无效或已被擦除", nameof(id));
        }

        /// <summary>
        /// 验证 Key 是否有效
        /// </summary>
        private static void ValidateKey(string key)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key 不能为空", nameof(key));
        }

        /// <summary>
        /// 验证 Model 是否有效
        /// </summary>
        private static void ValidateModel(TModel model)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
        }

        /// <summary>
        /// 验证 Model 列表是否有效
        /// </summary>
        private static void ValidateModels(List<TModel> models)
        {
            if (models == null) throw new ArgumentNullException(nameof(models));
        }

        /// <summary>
        /// 在事务上下文中执行转换（解决 AutoMapper 转换时需要事务的问题）
        /// </summary>
        private static T ConvertInTransaction<T>(Database db, Func<T> convertAction)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var result = convertAction();
                tr.Commit(); // 只读事务也必须提交，否则会阻止其他写入操作
                return result;
            }
        }

        /// <summary>
        /// 生成实体级缓存的唯一 Key（通过 Entity）
        /// </summary>
        private static string BuildEntityKey(string key, Entity entity)
        {
            return $"{key}_{entity.ObjectId.Handle.Value}";
        }

        /// <summary>
        /// 生成实体级缓存的唯一 Key（通过 ObjectId）
        /// </summary>
        private static string BuildEntityKey(string key, ObjectId id)
        {
            return $"{key}_{id.Handle.Value}";
        }

        /// <summary>
        /// 安全获取实体（事务只读）
        /// </summary>
        private static Entity GetEntitySafe(ObjectId id)
        {
            if (id.IsNull || id.IsErased) return null;
            try
            {
                using (var tr = id.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    return tr.GetObject(id, OpenMode.ForRead) as Entity;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 安全获取实体（事务写入）
        /// </summary>
        private static Entity GetEntityForWrite(ObjectId id, out Transaction tr)
        {
            tr = null;
            if (id.IsNull || id.IsErased) return null;
            try
            {
                tr = id.Database.TransactionManager.StartTransaction();
                return tr.GetObject(id, OpenMode.ForWrite) as Entity;
            }
            catch
            {
                tr?.Dispose();
                tr = null;
                return null;
            }
        }

        // ============================================================
        // NodCache（图纸级）操作
        // ============================================================

        // ----- NodCache 单个实体 -----

        /// <summary>
        /// 从 NodCache 获取单个实体（可能返回 null）
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>尝试从 RuntimeCache 获取</item>
        ///   <item>若未命中，从 NodCache 加载 DTO</item>
        ///   <item>使用 MapTo 或自定义委托转换为 Model（事务包裹）</item>
        ///   <item>存入 RuntimeCache 以便下次快速访问</item>
        /// </list>
        /// </summary>
        public static TModel GetSingle(Database db, string key, Func<TDto, Database, TModel> convertDtoToModel = null)
        {
            ValidateDatabase(db);
            ValidateKey(key);

            // 1. 从 RuntimeCache 获取
            try
            {
                var cached = RuntimeCache<TModel>.Get(db, key);
                if (cached != null)
                {
                    //Debug.WriteLine($"[RuntimeCacheService] 命中 NodCache 单例缓存: {key}");
                    return cached;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 读取失败: {ex.Message}");
            }

            // 2. 从 NodCache 加载
            TDto dto;
            try
            {
                dto = NodCache.GetData<TDto>(db, key);
                //Debug.WriteLine($"[RuntimeCacheService] 从 NodCache 读取单例: {key}, 结果: {(dto == null ? "null" : "有数据")}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] NodCache 读取失败: {ex.Message}");
                return default(TModel);
            }

            if (dto == null) return default(TModel);

            // 3. 转换为 Model（事务包裹）
            TModel model;
            try
            {
                if (convertDtoToModel != null)
                {
                    // 用户自定义委托，由调用方保证事务
                    model = convertDtoToModel(dto, db);
                }
                else
                {
                    // ★ 使用事务包裹 MapTo
                    model = ConvertInTransaction(db, () => dto.MapTo<TDto, TModel>());
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] DTO → Model 转换失败: {ex.Message}");
                return default(TModel);
            }

            // 4. 存入 RuntimeCache
            try
            {
                RuntimeCache<TModel>.Set(db, model, key);
                //Debug.WriteLine($"[RuntimeCacheService] 已存入 NodCache 单例 RuntimeCache: {key}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 写入失败: {ex.Message}");
            }

            return model;
        }

        /// <summary>
        /// ★★★ 从 NodCache 获取或创建单个实体（保证返回非 null）★★★
        /// 
        /// <para><b>适用场景</b></para>
        /// 当数据不存在时，自动调用 <paramref name="createDefault"/> 创建默认值并保存，
        /// 避免用户在业务层重复判空。
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>调用 <see cref="GetSingle"/> 尝试获取数据</item>
        ///   <item>若存在则直接返回</item>
        ///   <item>若不存在，调用 <paramref name="createDefault"/> 创建默认值</item>
        ///   <item>调用 <see cref="SaveSingle"/> 保存默认值</item>
        ///   <item>返回创建的 Model</item>
        /// </list>
        /// </summary>
        public static TModel GetOrCreateSingle(Database db, string key, Func<TModel> createDefault, Func<TDto, Database, TModel> convertDtoToModel = null)
        {
            ValidateDatabase(db);
            ValidateKey(key);
            if (createDefault == null)
                throw new ArgumentNullException(nameof(createDefault));

            var model = GetSingle(db, key, convertDtoToModel);
            if (model != null)
                return model;

            model = createDefault();
            SaveSingle(db, model, key);
            //Debug.WriteLine($"[RuntimeCacheService] 已创建并保存 NodCache 单例: {key}");
            return model;
        }

        /// <summary>
        /// 保存单个实体到 NodCache
        /// <para><b>事务保证</b>：Model → DTO 转换在事务中执行，确保 Handle 解析正常</para>
        /// <para><b>持久化保证</b>：保存后<b>同步刷写 NOD</b>（在撤销作用域内立即落盘）</para>
        /// </summary>
        public static void SaveSingle(Database db, TModel model, string key, Func<TModel, Database, TDto> convertModelToDto = null)
        {
            ValidateDatabase(db);
            ValidateKey(key);
            ValidateModel(model);

            // 1. 更新 RuntimeCache
            try
            {
                RuntimeCache<TModel>.Set(db, model, key);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 更新失败: {ex.Message}");
            }

            // 2. 转换为 DTO（事务包裹）
            TDto dto;
            try
            {
                if (convertModelToDto != null)
                {
                    // 用户自定义委托，由调用方保证事务
                    dto = convertModelToDto(model, db);
                }
                else
                {
                    // ★ 使用事务包裹 MapTo
                    dto = ConvertInTransaction(db, () => model.MapTo<TModel, TDto>());
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] Model → DTO 转换失败: {ex.Message}");
                throw new InvalidOperationException($"保存失败: {ex.Message}", ex);
            }

            // 3. 存入 NodCache
            try
            {
                NodCache.UpdateData(db, dto, key);
                //Debug.WriteLine($"[RuntimeCacheService] 已保存到 NodCache 单例: {key}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] NodCache 写入失败: {ex.Message}");
                throw new InvalidOperationException($"保存失败: {ex.Message}", ex);
            }

            // 4. 同步刷写 NOD（单例存储类型为 TDto，Flush<TDto> 与之匹配）
            try
            {
                NodCache.Flush<TDto>(db, key);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] NodCache 单例同步刷写失败: {ex.Message}");
                throw new InvalidOperationException($"保存失败: {ex.Message}", ex);
            }
        }

        // ----- NodCache 实体列表 -----


        /// <summary>
        /// 从 NodCache 获取实体列表（永远返回非 null 列表）
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>尝试从 RuntimeCache 获取</item>
        ///   <item>若未命中，从 NodCache 加载 DTO 列表</item>
        ///   <item>使用 MapToList 或自定义委托转换为 Model 列表</item>
        ///   <item>存入 RuntimeCache 以便下次快速访问</item>
        /// </list>
        /// </summary>
        public static List<TModel> GetList( string key, Func<TDto, Database, TModel> convertDtoToModel = null)
        {
            return GetList(HostApplicationServices.WorkingDatabase, key, convertDtoToModel);
        }

        /// <summary>
        /// 从 NodCache 获取实体列表（永远返回非 null 列表）
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>尝试从 RuntimeCache 获取</item>
        ///   <item>若未命中，从 NodCache 加载 DTO 列表</item>
        ///   <item>使用 MapToList 或自定义委托转换为 Model 列表（事务包裹）</item>
        ///   <item>存入 RuntimeCache 以便下次快速访问</item>
        /// </list>
        /// </summary>
        public static List<TModel> GetList(Database db, string key, Func<TDto, Database, TModel> convertDtoToModel = null)
        {
            ValidateDatabase(db);
            ValidateKey(key);

            // 1. 从 RuntimeCache 获取
            try
            {
                var cached = RuntimeCache<List<TModel>>.Get(db, key);
                if (cached != null)
                {
                    //Debug.WriteLine($"[RuntimeCacheService] 命中 NodCache 列表缓存: {key}");
                    return cached;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 读取失败: {ex.Message}");
            }

            // 2. 从 NodCache 加载
            List<TDto> dtos;
            try
            {
                dtos = NodCache.GetData<List<TDto>>(db, key);
                //Debug.WriteLine($"[RuntimeCacheService] 从 NodCache 读取列表: {key}, Count={dtos?.Count ?? 0}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] NodCache 读取失败: {ex.Message}");
                return new List<TModel>();
            }

            if (dtos == null || dtos.Count == 0)
                return new List<TModel>();

            // 3. 转换为 Model 列表（事务包裹）
            List<TModel> models;
            try
            {
                if (convertDtoToModel != null)
                {
                    // 用户自定义委托，由调用方保证事务
                    models = dtos.Select(d => convertDtoToModel(d, db)).ToList();
                }
                else
                {
                    // ★ 使用事务包裹 MapToList
                    models = ConvertInTransaction(db, () => dtos.MapToList<TDto, TModel>().ToList());
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] DTO → Model 转换失败: {ex.Message}");
                return new List<TModel>();
            }

            // 4. 存入 RuntimeCache
            try
            {
                RuntimeCache<List<TModel>>.Set(db, models, key);
                //Debug.WriteLine($"[RuntimeCacheService] 已存入 NodCache 列表 RuntimeCache: {key}, Count={models.Count}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 写入失败: {ex.Message}");
            }

            return models;
        }

        /// <summary>
        /// ★★★ 从 NodCache 获取或创建实体列表（保证返回非 null 列表）★★★
        /// 
        /// <para><b>适用场景</b></para>
        /// 当业务逻辑要求数据必须存在时，自动创建默认列表并保存，
        /// 避免用户在业务层重复判空和初始化。
        /// </summary>
        public static List<TModel> GetOrCreateList(Database db, string key, Func<List<TModel>> createDefault, Func<TDto, Database, TModel> convertDtoToModel = null)
        {
            ValidateDatabase(db);
            ValidateKey(key);
            if (createDefault == null)
                throw new ArgumentNullException(nameof(createDefault));

            var models = GetList(db, key, convertDtoToModel);
            if (models.Count > 0)
                return models;

            models = createDefault();
            SaveList(db, models, key);
            //Debug.WriteLine($"[RuntimeCacheService] 已创建并保存 NodCache 列表: {key}, Count={models.Count}");
            return models;
        }


        /// <summary>
        /// 保存实体列表到 NodCache
        /// </summary>
        public static void SaveList(List<TModel> models, string key, Func<TModel, Database, TDto> convertModelToDto = null)
        {
            var doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument; //获取正在执行的cad文件
            Database db = doc.Database;
            SaveList(db, models, key, convertModelToDto);
        }

        /// <summary>
        /// 保存实体列表到 NodCache
        /// <para><b>事务保证</b>：Model 列表 → DTO 列表转换在事务中执行，确保 Handle 解析正常</para>
        /// <para><b>持久化保证</b>：保存后<b>同步刷写 NOD</b>（在撤销作用域内立即落盘；
        /// 注意 Flush 泛型必须为 <c>List&lt;TDto&gt;</c>，与存储类型一致）</para>
        /// </summary>
        public static void SaveList(Database db, List<TModel> models, string key, Func<TModel, Database, TDto> convertModelToDto = null)
        {
            ValidateDatabase(db);
            ValidateKey(key);
            ValidateModels(models);

            // 1. 更新 RuntimeCache
            try
            {
                RuntimeCache<List<TModel>>.Set(db, models, key);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 更新失败: {ex.Message}");
            }

            // 2. 转换为 DTO 列表（事务包裹）
            List<TDto> dtos;
            try
            {
                if (convertModelToDto != null)
                {
                    // 用户自定义委托，由调用方保证事务
                    dtos = models.Select(m => convertModelToDto(m, db)).ToList();
                }
                else
                {
                    // ★ 使用事务包裹 MapToList
                    dtos = ConvertInTransaction(db, () => models.MapToList<TModel, TDto>().ToList());
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] Model → DTO 转换失败: {ex.Message}");
                throw new InvalidOperationException($"保存失败: {ex.Message}", ex);
            }

            // 3. 存入 NodCache
            try
            {
                NodCache.UpdateData(db, dtos, key);
                //Debug.WriteLine($"[RuntimeCacheService] 已保存到 NodCache 列表: {key}, Count={dtos.Count}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] NodCache 写入失败: {ex.Message}");
                throw new InvalidOperationException($"保存失败: {ex.Message}", ex);
            }

            // 4. 同步刷写 NOD（在撤销作用域内落盘，保证撤销一致性与立即持久化）
            // ★ 注意：UpdateData 的数据类型是 List<TDto>，Flush 必须使用同一类型 List<TDto>，
            //   否则会操作 CacheManager<TDto> 的另一个单例实例，导致刷写落空
            try
            {
                NodCache.Flush<List<TDto>>(db, key);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] NodCache 同步刷写失败: {ex.Message}");
                throw new InvalidOperationException($"保存失败: {ex.Message}", ex);
            }
        }

        // ----- NodCache 辅助方法 -----

        /// <summary>
        /// 清除 NodCache 数据（清空 NOD 和 RuntimeCache）
        /// </summary>
        public static void ClearNodCache(Database db, string key)
        {
            ValidateDatabase(db);
            ValidateKey(key);

            try { RuntimeCache<TModel>.Cleanup(db, key); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 单例清理失败: {ex.Message}"); }
            try { RuntimeCache<List<TModel>>.Cleanup(db, key); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 列表清理失败: {ex.Message}"); }

            // ★ 修正历史遗留问题：业务数据以 List<TDto> 存储（SaveList 写入），
            //   清空必须使用同一类型 List<TDto>，写入空列表并同步落盘。
            //   原实现用 default(TDto)（单元素类型）操作的是 CacheManager<TDto> 的另一实例，
            //   无法真正清空 CacheManager<List<TDto>> 的数据。
            //   注：空列表而非 null，与"无数据返回空列表"的读取约定一致。
            try { NodCache.UpdateData(db, new List<TDto>(), key); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] NodCache 清空失败: {ex.Message}"); }

            // ★ 同步刷写，确保 NOD 实际被清空（不依赖防抖定时器）
            try { NodCache.Flush<List<TDto>>(db, key); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] NodCache 清空同步刷写失败: {ex.Message}"); }
        }

        /// <summary>
        /// 刷新 NodCache 缓存（强制从 NOD 重新加载）
        /// <para>仅清除内存缓存并使 CacheManager 失效，<b>不修改 NOD 数据</b>；
        /// 与 <see cref="ClearNodCache"/>（真正清空 NOD）职责分离。</para>
        /// </summary>
        public static void RefreshNodCache(Database db, string key)
        {
            ValidateDatabase(db);
            ValidateKey(key);

            // 1. 清除 RuntimeCache 内存模型
            try { RuntimeCache<TModel>.Cleanup(db, key); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 单例清理失败: {ex.Message}"); }
            try { RuntimeCache<List<TModel>>.Cleanup(db, key); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 列表清理失败: {ex.Message}"); }

            // 2. 使 CacheManager 失效（单例 + 列表），下次 Get 时强制从 NOD 重新加载
            try { NodCache.Invalidate<TDto>(db, key); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] NodCache 单例失效失败: {ex.Message}"); }
            try { NodCache.Invalidate<List<TDto>>(db, key); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] NodCache 列表失效失败: {ex.Message}"); }
        }

        /// <summary>
        /// 检查 NodCache 是否有数据
        /// </summary>
        public static bool HasNodCacheData(Database db, string key)
        {
            try
            {
                var single = RuntimeCache<TModel>.Get(db, key);
                if (single != null) return true;
                var list = RuntimeCache<List<TModel>>.Get(db, key);
                if (list != null && list.Count > 0) return true;

                var dto = NodCache.GetData<TDto>(db, key);
                if (dto != null) return true;
                var dtos = NodCache.GetData<List<TDto>>(db, key);
                return dtos != null && dtos.Count > 0;
            }
            catch { return false; }
        }

        // ============================================================
        // EntityCache（实体级）操作
        // ============================================================

        // ----- EntityCache 单个实体（基于 Entity） -----

        /// <summary>
        /// 从 EntityCache 获取单个实体（通过 Entity）（可能返回 null）
        /// </summary>
        public static TModel GetSingle(Entity entity, string key, Func<TDto, Entity, TModel> convertDtoToModel = null)
        {
            ValidateEntity(entity);
            ValidateKey(key);
            return GetSingleInternal(entity.Database, entity.ObjectId, key, convertDtoToModel);
        }

        /// <summary>
        /// ★★★ 从 EntityCache 获取或创建单个实体（通过 Entity）（保证返回非 null）★★★
        /// </summary>
        public static TModel GetOrCreateSingle(Entity entity, string key, Func<TModel> createDefault, Func<TDto, Entity, TModel> convertDtoToModel = null)
        {
            ValidateEntity(entity);
            ValidateKey(key);
            if (createDefault == null)
                throw new ArgumentNullException(nameof(createDefault));

            var model = GetSingle(entity, key, convertDtoToModel);
            if (model != null)
                return model;

            model = createDefault();
            SaveSingle(entity, model, key);
            return model;
        }

        /// <summary>
        /// 保存单个实体到 EntityCache（通过 Entity）
        /// </summary>
        public static void SaveSingle(Entity entity, TModel model, string key, Func<TModel, Entity, TDto> convertModelToDto = null)
        {
            ValidateEntity(entity);
            ValidateKey(key);
            ValidateModel(model);
            SaveSingleInternal(entity.Database, entity.ObjectId, model, key, convertModelToDto);
        }

        // ----- EntityCache 实体列表（基于 Entity） -----

        /// <summary>
        /// 从 EntityCache 获取实体列表（通过 Entity）（永远返回非 null 列表）
        /// </summary>
        public static List<TModel> GetList(Entity entity, string key, Func<TDto, Entity, TModel> convertDtoToModel = null)
        {
            ValidateEntity(entity);
            ValidateKey(key);
            return GetListInternal(entity.Database, entity.ObjectId, key, convertDtoToModel);
        }

        /// <summary>
        /// ★★★ 从 EntityCache 获取或创建实体列表（通过 Entity）（保证返回非 null 列表）★★★
        /// </summary>
        public static List<TModel> GetOrCreateList(Entity entity, string key, Func<List<TModel>> createDefault, Func<TDto, Entity, TModel> convertDtoToModel = null)
        {
            ValidateEntity(entity);
            ValidateKey(key);
            if (createDefault == null)
                throw new ArgumentNullException(nameof(createDefault));

            var models = GetList(entity, key, convertDtoToModel);
            if (models.Count > 0)
                return models;

            models = createDefault();
            SaveList(entity, models, key);
            return models;
        }

        /// <summary>
        /// 保存实体列表到 EntityCache（通过 Entity）
        /// </summary>
        public static void SaveList(Entity entity, List<TModel> models, string key, Func<TModel, Entity, TDto> convertModelToDto = null)
        {
            ValidateEntity(entity);
            ValidateKey(key);
            ValidateModels(models);
            SaveListInternal(entity.Database, entity.ObjectId, models, key, convertModelToDto);
        }

        // ----- EntityCache 单个实体（基于 ObjectId） -----

        /// <summary>
        /// 从 EntityCache 获取单个实体（通过 ObjectId）（可能返回 null）
        /// </summary>
        public static TModel GetSingle(ObjectId id, string key, Func<TDto, Entity, TModel> convertDtoToModel = null)
        {
            ValidateObjectId(id);
            ValidateKey(key);
            return GetSingleInternal(id.Database, id, key, convertDtoToModel);
        }

        /// <summary>
        /// ★★★ 从 EntityCache 获取或创建单个实体（通过 ObjectId）（保证返回非 null）★★★
        /// </summary>
        public static TModel GetOrCreateSingle(ObjectId id, string key, Func<TModel> createDefault, Func<TDto, Entity, TModel> convertDtoToModel = null)
        {
            ValidateObjectId(id);
            ValidateKey(key);
            if (createDefault == null)
                throw new ArgumentNullException(nameof(createDefault));

            var model = GetSingle(id, key, convertDtoToModel);
            if (model != null)
                return model;

            model = createDefault();
            SaveSingle(id, model, key);
            return model;
        }

        /// <summary>
        /// 保存单个实体到 EntityCache（通过 ObjectId）
        /// </summary>
        public static void SaveSingle(ObjectId id, TModel model, string key, Func<TModel, Entity, TDto> convertModelToDto = null)
        {
            ValidateObjectId(id);
            ValidateKey(key);
            ValidateModel(model);
            SaveSingleInternal(id.Database, id, model, key, convertModelToDto);
        }

        // ----- EntityCache 实体列表（基于 ObjectId） -----

        /// <summary>
        /// 从 EntityCache 获取实体列表（通过 ObjectId）（永远返回非 null 列表）
        /// </summary>
        public static List<TModel> GetList(ObjectId id, string key, Func<TDto, Entity, TModel> convertDtoToModel = null)
        {
            ValidateObjectId(id);
            ValidateKey(key);
            return GetListInternal(id.Database, id, key, convertDtoToModel);
        }

        /// <summary>
        /// ★★★ 从 EntityCache 获取或创建实体列表（通过 ObjectId）（保证返回非 null 列表）★★★
        /// </summary>
        public static List<TModel> GetOrCreateList(ObjectId id, string key, Func<List<TModel>> createDefault, Func<TDto, Entity, TModel> convertDtoToModel = null)
        {
            ValidateObjectId(id);
            ValidateKey(key);
            if (createDefault == null)
                throw new ArgumentNullException(nameof(createDefault));

            var models = GetList(id, key, convertDtoToModel);
            if (models.Count > 0)
                return models;

            models = createDefault();
            SaveList(id, models, key);
            return models;
        }

        /// <summary>
        /// 保存实体列表到 EntityCache（通过 ObjectId）
        /// </summary>
        public static void SaveList(ObjectId id, List<TModel> models, string key, Func<TModel, Entity, TDto> convertModelToDto = null)
        {
            ValidateObjectId(id);
            ValidateKey(key);
            ValidateModels(models);
            SaveListInternal(id.Database, id, models, key, convertModelToDto);
        }

        // ----- EntityCache 辅助方法 -----

        /// <summary>
        /// 清除 EntityCache 数据（通过 Entity）
        /// </summary>
        public static void ClearEntityCache(Entity entity, string key)
        {
            ValidateEntity(entity);
            ValidateKey(key);
            ClearEntityCacheInternal(entity.Database, entity.ObjectId, key);
        }

        /// <summary>
        /// 清除 EntityCache 数据（通过 ObjectId）
        /// </summary>
        public static void ClearEntityCache(ObjectId id, string key)
        {
            ValidateObjectId(id);
            ValidateKey(key);
            ClearEntityCacheInternal(id.Database, id, key);
        }

        /// <summary>
        /// 刷新 EntityCache 缓存（通过 Entity）
        /// </summary>
        public static void RefreshEntityCache(Entity entity, string key)
        {
            ClearEntityCache(entity, key);
            // 下次 Get 时自动重新加载
        }

        /// <summary>
        /// 刷新 EntityCache 缓存（通过 ObjectId）
        /// </summary>
        public static void RefreshEntityCache(ObjectId id, string key)
        {
            ClearEntityCache(id, key);
            // 下次 Get 时自动重新加载
        }

        /// <summary>
        /// 检查 EntityCache 是否有数据（通过 Entity）
        /// </summary>
        public static bool HasEntityCacheData(Entity entity, string key)
        {
            ValidateEntity(entity);
            ValidateKey(key);
            return HasEntityCacheDataInternal(entity.Database, entity.ObjectId, key);
        }

        /// <summary>
        /// 检查 EntityCache 是否有数据（通过 ObjectId）
        /// </summary>
        public static bool HasEntityCacheData(ObjectId id, string key)
        {
            ValidateObjectId(id);
            ValidateKey(key);
            return HasEntityCacheDataInternal(id.Database, id, key);
        }

        // ============================================================
        // 内部核心实现（统一处理 Entity 和 ObjectId）
        // ============================================================

        /// <summary>
        /// 核心：从 EntityCache 获取单个实体
        /// <para><b>注意</b>：DTO→Model 转换在独立事务内完成，保证 Handle 解析正常；DTO 读取由 EntityCache 内部事务完成</para>
        /// </summary>
        private static TModel GetSingleInternal(Database db, ObjectId id, string key, Func<TDto, Entity, TModel> convertDtoToModel)
        {
            string entityKey = BuildEntityKey(key, id);

            // 1. 从 RuntimeCache 获取
            try
            {
                var cached = RuntimeCache<TModel>.Get(db, entityKey);
                if (cached != null)
                {
                    //Debug.WriteLine($"[RuntimeCacheService] 命中 EntityCache 单例缓存: {entityKey}");
                    return cached;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 读取失败: {ex.Message}");
            }

            // 2. 从 EntityCache 加载 DTO（内部事务完成）
            TDto dto;
            Entity entity = null;
            try
            {
                entity = GetEntitySafe(id);
                if (entity == null) return default(TModel);

                dto = EntityCache.GetData<TDto>(entity, key);
                //Debug.WriteLine($"[RuntimeCacheService] 从 EntityCache 读取单例: {entityKey}, 结果: {(dto == null ? "null" : "有数据")}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] EntityCache 读取失败: {ex.Message}");
                return default(TModel);
            }
            finally
            {
                entity?.Dispose();
            }

            if (dto == null) return default(TModel);

            // 3. 转换为 Model（在事务内）
            TModel model;
            try
            {
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var liveEntity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (liveEntity == null) return default(TModel);

                    if (convertDtoToModel != null)
                        model = convertDtoToModel(dto, liveEntity);
                    else
                        model = dto.MapTo<TDto, TModel>(); // 已在事务内
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] DTO → Model 转换失败: {ex.Message}");
                return default(TModel);
            }

            // 4. 存入 RuntimeCache
            try
            {
                RuntimeCache<TModel>.Set(db, model, entityKey);
                //Debug.WriteLine($"[RuntimeCacheService] 已存入 EntityCache 单例 RuntimeCache: {entityKey}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 写入失败: {ex.Message}");
            }

            return model;
        }

        /// <summary>
        /// 核心：保存单个实体到 EntityCache
        /// <para><b>注意</b>：转换和写入在同一事务内完成</para>
        /// </summary>
        private static void SaveSingleInternal(Database db, ObjectId id, TModel model, string key, Func<TModel, Entity, TDto> convertModelToDto)
        {
            string entityKey = BuildEntityKey(key, id);
            Entity entity = null;
            Transaction tr = null;

            try
            {
                entity = GetEntityForWrite(id, out tr);
                if (entity == null)
                    throw new InvalidOperationException($"无法打开实体 ObjectId: {id}");

                // 更新 RuntimeCache（先更新，即使后续失败也不影响，因为事务回滚后，内存缓存可能不一致，但可接受）
                try { RuntimeCache<TModel>.Set(db, model, entityKey); }
                catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 更新失败: {ex.Message}"); }

                // 转换为 DTO（在事务内）
                TDto dto;
                if (convertModelToDto != null)
                    dto = convertModelToDto(model, entity);
                else
                    dto = model.MapTo<TModel, TDto>(); // 已在事务内

                // 存入 EntityCache
                EntityCache.SetData(entity, dto, key);

                tr.Commit();
                //Debug.WriteLine($"[RuntimeCacheService] 已保存到 EntityCache 单例: {entityKey}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] 保存失败: {ex.Message}");
                throw new InvalidOperationException($"保存失败: {ex.Message}", ex);
            }
            finally
            {
                tr?.Dispose();
                entity?.Dispose();
            }
        }

        /// <summary>
        /// 核心：从 EntityCache 获取实体列表
        /// <para><b>注意</b>：DTO→Model 列表转换在独立事务内完成，保证 Handle 解析正常；DTO 读取由 EntityCache 内部事务完成</para>
        /// </summary>
        private static List<TModel> GetListInternal(Database db, ObjectId id, string key, Func<TDto, Entity, TModel> convertDtoToModel)
        {
            string entityKey = BuildEntityKey(key, id);

            // 1. 从 RuntimeCache 获取
            try
            {
                var cached = RuntimeCache<List<TModel>>.Get(db, entityKey);
                if (cached != null)
                {
                    //Debug.WriteLine($"[RuntimeCacheService] 命中 EntityCache 列表缓存: {entityKey}");
                    return cached;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 读取失败: {ex.Message}");
            }

            // 2. 从 EntityCache 加载
            List<TDto> dtos;
            Entity entity = null;
            try
            {
                entity = GetEntitySafe(id);
                if (entity == null) return new List<TModel>();

                dtos = EntityCache.GetData<List<TDto>>(entity, key);
                //Debug.WriteLine($"[RuntimeCacheService] 从 EntityCache 读取列表: {entityKey}, Count={dtos?.Count ?? 0}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] EntityCache 读取失败: {ex.Message}");
                return new List<TModel>();
            }
            finally
            {
                entity?.Dispose();
            }

            if (dtos == null || dtos.Count == 0)
                return new List<TModel>();

            // 3. 转换为 Model 列表（在事务内）
            List<TModel> models;
            try
            {
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var liveEntity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (liveEntity == null) return new List<TModel>();

                    if (convertDtoToModel != null)
                        models = dtos.Select(d => convertDtoToModel(d, liveEntity)).ToList();
                    else
                        models = dtos.MapToList<TDto, TModel>().ToList(); // 已在事务内
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] DTO → Model 转换失败: {ex.Message}");
                return new List<TModel>();
            }

            // 4. 存入 RuntimeCache
            try
            {
                RuntimeCache<List<TModel>>.Set(db, models, entityKey);
                //Debug.WriteLine($"[RuntimeCacheService] 已存入 EntityCache 列表 RuntimeCache: {entityKey}, Count={models.Count}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 写入失败: {ex.Message}");
            }

            return models;
        }

        /// <summary>
        /// 核心：保存实体列表到 EntityCache
        /// <para><b>注意</b>：转换和写入在同一事务内完成</para>
        /// </summary>
        private static void SaveListInternal(Database db, ObjectId id, List<TModel> models, string key, Func<TModel, Entity, TDto> convertModelToDto)
        {
            string entityKey = BuildEntityKey(key, id);
            Entity entity = null;
            Transaction tr = null;

            try
            {
                entity = GetEntityForWrite(id, out tr);
                if (entity == null)
                    throw new InvalidOperationException($"无法打开实体 ObjectId: {id}");

                // 更新 RuntimeCache
                try { RuntimeCache<List<TModel>>.Set(db, models, entityKey); }
                catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 更新失败: {ex.Message}"); }

                // 转换为 DTO 列表（在事务内）
                List<TDto> dtos;
                if (convertModelToDto != null)
                    dtos = models.Select(m => convertModelToDto(m, entity)).ToList();
                else
                    dtos = models.MapToList<TModel, TDto>().ToList(); // 已在事务内

                // 存入 EntityCache
                EntityCache.SetData(entity, dtos, key);

                tr.Commit();
                //Debug.WriteLine($"[RuntimeCacheService] 已保存到 EntityCache 列表: {entityKey}, Count={dtos.Count}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] 保存失败: {ex.Message}");
                throw new InvalidOperationException($"保存失败: {ex.Message}", ex);
            }
            finally
            {
                tr?.Dispose();
                entity?.Dispose();
            }
        }

        /// <summary>
        /// 核心：清除 EntityCache 数据
        /// </summary>
        private static void ClearEntityCacheInternal(Database db, ObjectId id, string key)
        {
            string entityKey = BuildEntityKey(key, id);

            try { RuntimeCache<TModel>.Cleanup(db, entityKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 单例清理失败: {ex.Message}"); }
            try { RuntimeCache<List<TModel>>.Cleanup(db, entityKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 列表清理失败: {ex.Message}"); }

            Entity entity = null;
            Transaction tr = null;
            try
            {
                entity = GetEntityForWrite(id, out tr);
                if (entity != null)
                {
                    EntityCache.RemoveData(entity, key);
                    tr?.Commit();
                    //Debug.WriteLine($"[RuntimeCacheService] EntityCache 已清除: {entityKey}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] EntityCache 清除失败: {ex.Message}");
            }
            finally
            {
                tr?.Dispose();
                entity?.Dispose();
            }
        }

        /// <summary>
        /// 核心：检查 EntityCache 是否有数据
        /// </summary>
        private static bool HasEntityCacheDataInternal(Database db, ObjectId id, string key)
        {
            string entityKey = BuildEntityKey(key, id);

            try
            {
                var single = RuntimeCache<TModel>.Get(db, entityKey);
                if (single != null) return true;
                var list = RuntimeCache<List<TModel>>.Get(db, entityKey);
                if (list != null && list.Count > 0) return true;
            }
            catch { }

            Entity entity = null;
            try
            {
                entity = GetEntitySafe(id);
                if (entity != null)
                    return EntityCache.HasData(entity, key);
            }
            catch { }
            finally
            {
                entity?.Dispose();
            }

            return false;
        }

        // ============================================================
        // 删除方法（彻底移除 Key）
        // ============================================================

        /// <summary>
        /// ★★★ 彻底删除 NodCache 中指定 Key 的数据（删除 NOD 条目 + 清理内存缓存）★★★
        /// 
        /// <para><b>与 ClearNodCache 的区别</b></para>
        /// <list type="bullet">
        ///   <item><see cref="ClearNodCache"/>：清空数据，但保留 NOD 条目（写入空值）</item>
        ///   <item><see cref="RemoveNodKey"/>：彻底删除 NOD 条目，释放存储空间</item>
        /// </list>
        /// 
        /// <para><b>适用场景</b></para>
        /// 当业务数据不再需要时，彻底移除该 Key，避免 NOD 中残留无用条目。
        /// </summary>
        public static void RemoveNodKey(Database db, string userKey)
        {
            ValidateDatabase(db);
            ValidateKey(userKey);

            // 1. 构建完整的 NOD Key
            string fullNodKey = CacheKeyHelper.BuildNodKey(userKey);

            // 2. 清理 RuntimeCache（单个 + 列表）
            try { RuntimeCache<TModel>.Cleanup(db, userKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 单例清理失败: {ex.Message}"); }
            try { RuntimeCache<List<TModel>>.Cleanup(db, userKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 列表清理失败: {ex.Message}"); }

            // 3. 清理 CacheManager 内存容器（单例 + 列表都清理，兼容两种存储类型）
            CacheManager<TDto>.Instance.RemoveDataContainer(fullNodKey);
            CacheManager<List<TDto>>.Instance.RemoveDataContainer(fullNodKey);

            // 4. 从 NOD 中删除 DBDictionary 节点
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
                    if (nod.Contains(fullNodKey))
                    {
                        nod.Remove(fullNodKey);
                        //Debug.WriteLine($"[RuntimeCacheService] 已从 NOD 删除条目: {fullNodKey}");
                    }
                    tr.Commit();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] NOD 删除失败: {ex.Message}");
                throw new InvalidOperationException($"删除 NOD 数据失败: {ex.Message}", ex);
            }
        }

        // ----- EntityCache 删除方法（通过 Entity） -----

        /// <summary>
        /// ★★★ 彻底删除 EntityCache 中指定 Key 的数据（删除扩展字典条目 + 清理内存缓存）★★★
        /// </summary>
        public static void RemoveEntityKey(Entity entity, string userKey)
        {
            ValidateEntity(entity);
            ValidateKey(userKey);

            string entityKey = BuildEntityKey(userKey, entity);
            var db = entity.Database;

            // 1. 清理 RuntimeCache
            try { RuntimeCache<TModel>.Cleanup(db, entityKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 单例清理失败: {ex.Message}"); }
            try { RuntimeCache<List<TModel>>.Cleanup(db, entityKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 列表清理失败: {ex.Message}"); }

            // 2. 删除 EntityCache 条目
            try { EntityCache.RemoveData(entity, userKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] EntityCache 删除失败: {ex.Message}"); throw; }
        }

        // ----- EntityCache 删除方法（通过 ObjectId） -----

        /// <summary>
        /// ★★★ 彻底删除 EntityCache 中指定 Key 的数据（通过 ObjectId）★★★
        /// </summary>
        public static void RemoveEntityKey(ObjectId id, string userKey)
        {
            ValidateObjectId(id);
            ValidateKey(userKey);

            string entityKey = BuildEntityKey(userKey, id);
            var db = id.Database;

            // 1. 清理 RuntimeCache
            try { RuntimeCache<TModel>.Cleanup(db, entityKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 单例清理失败: {ex.Message}"); }
            try { RuntimeCache<List<TModel>>.Cleanup(db, entityKey); }
            catch (Exception ex) { Debug.WriteLine($"[RuntimeCacheService] RuntimeCache 列表清理失败: {ex.Message}"); }

            // 2. 删除 EntityCache 条目（需要打开实体）
            Entity entity = null;
            Transaction tr = null;
            try
            {
                entity = GetEntityForWrite(id, out tr);
                if (entity == null)
                    throw new InvalidOperationException($"无法打开实体 ObjectId: {id}");
                EntityCache.RemoveData(entity, userKey);
                tr.Commit();
                //Debug.WriteLine($"[RuntimeCacheService] EntityCache 已删除: {entityKey}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RuntimeCacheService] EntityCache 删除失败: {ex.Message}");
                throw;
            }
            finally
            {
                tr?.Dispose();
                entity?.Dispose();
            }
        }
    }
}