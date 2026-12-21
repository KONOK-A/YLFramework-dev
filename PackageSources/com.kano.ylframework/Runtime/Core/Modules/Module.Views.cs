using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Core
{
    public abstract partial class Module
    {
        private string[] _viewFallbackProjects = Array.Empty<string>();

        /// <summary>设置后续命名 View 和 Panel 的备用项目。按给定顺序去重，传 null 清空。</summary>
        /// <param name="projects">在主项目之后依次尝试的项目名。仅 Missing 和 LoadFailed 允许继续查找。</param>
        /// <exception cref="ArgumentException">序列包含 null 或空白名称，保留原绑定。</exception>
        public void BindViewFallbackProjects(IEnumerable<string> projects)
        {
            if (projects == null)
            {
                _viewFallbackProjects = Array.Empty<string>();
                return;
            }

            var ordered = new List<string>();
            foreach (string project in projects)
            {
                if (string.IsNullOrWhiteSpace(project))
                {
                    throw new ArgumentException("A fallback resource project name is required.", nameof(projects));
                }
                if (!ordered.Contains(project))
                {
                    ordered.Add(project);
                }
            }
            _viewFallbackProjects = ordered.ToArray();
        }

        /// <summary>每次接受命名请求时固定查找顺序。直接 Prefab 不访问项目配置。</summary>
        internal string[] CaptureViewProjects()
        {
            var fallbacks = _viewFallbackProjects;
            string primary = ProjectName;
            if (string.IsNullOrWhiteSpace(primary))
            {
                throw new InvalidOperationException($"Resource project name is required: {ModuleName}");
            }
            int count = Array.IndexOf(fallbacks, primary) < 0 ? fallbacks.Length + 1 : fallbacks.Length;
            var projects = new string[count];
            projects[0] = primary;
            int next = 1;
            foreach (var project in fallbacks)
            {
                if (project != primary)
                {
                    projects[next++] = project;
                }
            }
            return projects;
        }

        #region 移除View

        /// <summary>关闭本模块当前快照中的 View 和 Panel，保留它们借用的 Model。</summary>
        /// <remarks>归还加载的实例根时，仍在其下的子会话也会退出。即使按类型或资源名筛选，子会话也不必匹配筛选条件。</remarks>
        /// <exception cref="InvalidOperationException">快照涉及 OnOpen 中的窗口或其借用的实例根，整批拒绝清理。</exception>
        /// <exception cref="AggregateException">有多项清理失败。单项失败则重抛原异常。</exception>
        public void ClearView()
        {
            ViewManager.ClearView(this);
        }

        /// <summary>按调用时快照关闭指定类型及其派生类型的会话，保留借用的 Model。</summary>
        /// <typeparam name="T">筛选 View 或 Panel 的组件类型。</typeparam>
        /// <inheritdoc cref="ClearView()"/>
        public void ClearView<T>() where T : View
        {
            ViewManager.ClearView<T>(this);
        }

        /// <summary>按资源名筛选并关闭本模块的 View 和 Panel 会话。归还实例根时也会清理其下的子会话。</summary>
        /// <param name="assetName">登记时使用的资源地址或直接模板名称。</param>
        /// <exception cref="ArgumentNullException">名称为 null。</exception>
        /// <inheritdoc cref="ClearView()"/>
        public void ClearView(string assetName)
        {
            ViewManager.ClearView(this, assetName);
        }

        #endregion

        #region 加载View

        /// <summary>纳管已有普通 View，保留对象的激活和所有权。重复挂载沿用现有会话，参数由本次调用接管。</summary>
        /// <typeparam name="T">已有普通 View 的组件类型。</typeparam>
        /// <param name="view">已加载场景中的组件。窗口请用 AttachPanel。</param>
        /// <param name="loadViewArgs">首次挂载时供 OnLoaded 借读。重复挂载也会归还接管的参数。</param>
        /// <returns>传入的原组件，不自动挂接其子树。</returns>
        /// <exception cref="ArgumentNullException">组件为空或已销毁。</exception>
        /// <exception cref="ArgumentException">组件不属于已加载的场景。</exception>
        /// <exception cref="InvalidOperationException">模块不接受挂载、组件是窗口、登记冲突或参数无法接管。</exception>
        public T AttachView<T>(T view, LoadViewArgs loadViewArgs = null) where T : View
        {
            ViewManager.AttachView(this, view, loadViewArgs);
            return view;
        }

        /// <summary>纳管已有层级中的 View（含未激活对象），跳过尚未显式挂载的有参 Panel 及其子树。失败只撤销本次新增会话。</summary>
        /// <param name="root">已加载场景中的起点对象，扫描包含根自身。</param>
        /// <returns>参与挂载的组件列表，包括本模块已有会话。无匹配时为空。</returns>
        /// <exception cref="ArgumentNullException">根对象为空或已销毁。</exception>
        /// <exception cref="ArgumentException">待挂载组件不属于已加载的场景。</exception>
        /// <exception cref="InvalidOperationException">模块不接受挂载、登记冲突或窗口缺少可用的 UI 根。</exception>
        public List<View> AttachViews(GameObject root)
        {
            return ViewManager.AttachViews(this, root);
        }

        /// <summary>纳管已加载场景中的 View（含未激活对象），跳过尚未显式挂载的有参 Panel 及其子树。</summary>
        /// <param name="scene">扫描全部根对象的目标场景。</param>
        /// <returns>参与挂载的组件列表，包括本模块已有会话。无匹配时为空。</returns>
        /// <remarks>失败时只逆序撤销本次新登记的会话。</remarks>
        /// <exception cref="ArgumentException">场景无效或未加载。</exception>
        /// <exception cref="InvalidOperationException">模块不接受挂载、登记冲突或窗口缺少可用的 UI 根。</exception>
        public List<View> AttachViews(UnityEngine.SceneManagement.Scene scene)
        {
            return ViewManager.AttachViews(this, scene);
        }

        /// <summary>
        /// 按资源名同步取得并初始化 View，先查本模块资源项目，再按显式绑定的顺序查备用项目。
        /// </summary>
        /// <param name="assetName">模块资源项目内非空白的 Prefab 地址。</param>
        /// <param name="parent">放置实例的父节点。为 null 时使用当前活动场景。</param>
        /// <param name="loadViewArgs">可选的 LoadViewArgs.New 租用结果。即使入口拒绝，也会归还已接管的参数。</param>
        /// <returns>完成初始化的根 View。退出时用 Close 结束该会话。</returns>
        /// <exception cref="ArgumentException">地址为空白或 null，或传入的父节点已销毁。</exception>
        /// <exception cref="CoreResourceException">缺少资源服务或资源无法立即交付等不可回退的错误。</exception>
        /// <exception cref="InvalidOperationException">模块不接受加载、资源未找到、根不是普通 View 或参数无法接管。</exception>
        public View LoadView(string assetName, Transform parent = null, LoadViewArgs loadViewArgs = null)
        {
            return ViewManager.LoadView<View>(this, assetName, parent, loadViewArgs);
        }

        /// <summary>
        /// 按资源名同步取得 View，并要求根组件可赋给 T；资源查找不改变本模块归属。
        /// </summary>
        /// <typeparam name="T">要求根 View 可赋给的组件类型。</typeparam>
        /// <exception cref="InvalidCastException">找到的根 View 不能赋给 T。</exception>
        /// <inheritdoc cref="LoadView(string, Transform, LoadViewArgs)"/>
        public T LoadView<T>(string assetName, Transform parent = null, LoadViewArgs loadViewArgs = null) where T : View
        {
            return ViewManager.LoadView<T>(this, assetName, parent, loadViewArgs);
        }

        /// <summary>
        /// 从直接传入的 Prefab 同步取得并初始化 View，无需资源服务。
        /// </summary>
        /// <param name="prefab">根节点含普通 View 的模板，按模板自身的名称建立查询索引。</param>
        /// <param name="parent">放置实例的父节点。为 null 时使用当前活动场景。</param>
        /// <param name="loadViewArgs">可选的 LoadViewArgs.New 租用结果，只有根组件的 OnLoaded 可以借读。</param>
        /// <returns>完成初始化的根 View。退出时用 Close 结束该会话。</returns>
        /// <exception cref="ArgumentNullException">模板为空或已销毁。</exception>
        /// <exception cref="ArgumentException">传入的父节点已销毁。</exception>
        /// <exception cref="InvalidOperationException">模块不接受加载、根不是普通 View 或参数无法接管。</exception>
        public View LoadView(GameObject prefab, Transform parent = null, LoadViewArgs loadViewArgs = null)
        {
            return ViewManager.LoadView<View>(this, prefab, parent, loadViewArgs);
        }

        /// <summary>
        /// 从直接传入的 Prefab 同步取得 View，并要求根组件可赋给 T，不查找资源项目。
        /// </summary>
        /// <typeparam name="T">要求根 View 可赋给的组件类型。</typeparam>
        /// <exception cref="InvalidCastException">找到的根 View 不能赋给 T。</exception>
        /// <inheritdoc cref="LoadView(GameObject, Transform, LoadViewArgs)"/>
        public T LoadView<T>(GameObject prefab, Transform parent = null, LoadViewArgs loadViewArgs = null) where T : View
        {
            return ViewManager.LoadView<T>(this, prefab, parent, loadViewArgs);
        }

        /// <summary>
        /// 以类型短名作为项目内地址同步加载 View。先查 ProjectName，仅按显式绑定尝试备用项目。
        /// </summary>
        /// <typeparam name="T">同时决定资源地址和根组件类型的普通 View 类型。</typeparam>
        /// <param name="parent">放置实例的父节点。为 null 时使用当前活动场景。</param>
        /// <param name="loadViewArgs">可选的 LoadViewArgs.New 租用结果，由本次调用接管并归还。</param>
        /// <returns>完成初始化且类型匹配的根 View。</returns>
        /// <exception cref="ArgumentException">传入的父节点已销毁。</exception>
        /// <exception cref="CoreResourceException">未绑定资源服务或资源无法立即交付等不可回退的错误。</exception>
        /// <exception cref="InvalidOperationException">模块不接受加载、资源未找到、根不是普通 View 或参数无法接管。</exception>
        /// <exception cref="InvalidCastException">找到的根 View 不能赋给 T。</exception>
        public T LoadView<T>(Transform parent = null, LoadViewArgs loadViewArgs = null) where T : View
        {
            return LoadView<T>(typeof(T).Name, parent, loadViewArgs);
        }


        /// <summary>
        /// 创建独立的命名 View 请求，从下一帧按接纳时固定的本模块及备用项目顺序查找资源。
        /// </summary>
        /// <param name="assetName">项目内非空白的 Prefab 地址。</param>
        /// <param name="parent">实例跟随父节点的场景。为 null 时固定接受请求时的活动场景。</param>
        /// <param name="loadViewArgs">可选的 LoadViewArgs.New 租用结果，由本次请求接管并归还。</param>
        /// <returns>独立请求。缺少资源服务、加载或初始化失败时通过请求报告。</returns>
        /// <exception cref="ArgumentException">地址为 null 或空白，或传入的父节点已销毁。</exception>
        /// <exception cref="InvalidOperationException">接受时模块、项目或目标场景无效，或参数无法接管。</exception>
        public LoadViewRequest<View> LoadViewAsync(string assetName, Transform parent = null, LoadViewArgs loadViewArgs = null)
        {
            return ViewManager.LoadViewAsync<View>(this, assetName, parent, loadViewArgs);
        }

        /// <summary>
        /// 创建要求根组件可赋给 T 的命名 View 请求；资源来源不改变本模块的会话归属。
        /// </summary>
        /// <typeparam name="T">要求根 View 可赋给的组件类型。类型不匹配通过请求报告。</typeparam>
        /// <inheritdoc cref="LoadViewAsync(string, Transform, LoadViewArgs)"/>
        public LoadViewRequest<T> LoadViewAsync<T>(string assetName, Transform parent = null, LoadViewArgs loadViewArgs = null) where T : View
        {
            return ViewManager.LoadViewAsync<T>(this, assetName, parent, loadViewArgs);
        }

        /// <summary>
        /// 以类型短名作为项目内地址异步加载 View。接受请求时固定 ProjectName 和有序备用项目。
        /// </summary>
        /// <typeparam name="T">同时决定资源地址和根组件类型的普通 View 类型。</typeparam>
        /// <param name="parent">实例跟随父节点的场景。为 null 时固定接受请求时的活动场景。</param>
        /// <param name="loadViewArgs">可选的 LoadViewArgs.New 租用结果，由本次请求接管并归还。</param>
        /// <returns>独立请求。资源或类型不匹配等错误通过请求报告。</returns>
        /// <exception cref="ArgumentException">传入的父节点已销毁。</exception>
        /// <exception cref="InvalidOperationException">接受时模块、项目或目标场景无效，或参数无法接管。</exception>
        public LoadViewRequest<T> LoadViewAsync<T>(Transform parent = null, LoadViewArgs loadViewArgs = null) where T : View
        {
            return ViewManager.LoadViewAsync<T>(this, typeof(T).Name, parent, loadViewArgs);
        }

        #endregion
        #region 查询View

        /// <summary>查询本模块资源名及实例 ID 同时匹配的 View 或 Panel。</summary>
        /// <param name="assetName">登记时使用的资源地址或模板名称。</param>
        /// <param name="id">View 组件的 Unity 实例 ID。</param>
        /// <returns>匹配实例，未登记时返回 null。</returns>
        /// <exception cref="ArgumentNullException">资源名为 null。</exception>
        public View GetView(string assetName, int id)
        {
            return ViewManager.GetView(this, assetName, id);
        }

        /// <summary>按资源名和实例 ID 查询本模块的会话，并检查结果类型。</summary>
        /// <typeparam name="T">要求匹配实例可赋给的组件类型。</typeparam>
        /// <exception cref="InvalidCastException">已登记实例不能赋给 T。</exception>
        /// <inheritdoc cref="GetView(string, int)"/>
        public T GetView<T>(string assetName, int id) where T : View
        {
            return ViewManager.GetView<T>(this, assetName, id);
        }

        /// <summary>
        /// 按实例 ID 查询本模块的 View 或 Panel，包含未登记资源名的场景组件。
        /// </summary>
        /// <typeparam name="T">要求实例可赋给的组件类型。</typeparam>
        /// <param name="id">View 的 Unity 实例 ID。</param>
        /// <returns>ID 和类型均匹配的存活实例；不存在时为 null。</returns>
        /// <exception cref="InvalidCastException">已登记实例不能赋给 T。</exception>
        public T GetView<T>(int id) where T : View
        {
            return ViewManager.GetView<T>(this, id);
        }

        /// <summary>按资源名查询本模块的唯一匹配实例。</summary>
        /// <param name="assetName">登记时使用的资源地址或模板名称。</param>
        /// <returns>唯一匹配实例，未登记时返回 null。</returns>
        /// <exception cref="ArgumentNullException">资源名为 null。</exception>
        /// <exception cref="InvalidOperationException">同名实例不止一个，请指定 ID。</exception>
        public View GetView(string assetName)
        {
            return ViewManager.GetView(this, assetName);
        }

        /// <summary>先确定本模块的同名实例唯一，再检查类型。</summary>
        /// <typeparam name="T">要求匹配实例可赋给的组件类型，不参与同名筛选。</typeparam>
        /// <exception cref="InvalidCastException">唯一实例不能赋给 T。</exception>
        /// <inheritdoc cref="GetView(string)"/>
        public T GetView<T>(string assetName) where T : View
        {
            return ViewManager.GetView<T>(this, assetName);
        }

        /// <summary>
        /// 按组件类型及其派生类型查询本模块唯一实例，多个匹配时须指定 ID。
        /// </summary>
        /// <typeparam name="T">要匹配的组件类型。</typeparam>
        /// <returns>唯一可赋给 T 的实例；不存在时为 null。</returns>
        /// <exception cref="InvalidOperationException">可赋给 T 的实例不止一个，请指定 ID。</exception>
        public T GetView<T>() where T : View
        {
            return ViewManager.GetView<T>(this);
        }

        /// <summary>
        /// 按资源名查询本模块的全部 View 或 Panel。
        /// </summary>
        /// <param name="assetName">登记时使用的资源地址或模板名称。</param>
        /// <returns>匹配实例的独立列表；缺失时为空。</returns>
        /// <exception cref="ArgumentNullException">资源名为 null。</exception>
        public List<View> GetViews(string assetName)
        {
            return ViewManager.GetViews(this, assetName);
        }

        /// <summary>
        /// 按资源名和类型筛选本模块的 View 或 Panel。
        /// </summary>
        /// <typeparam name="T">筛选实例的基类或具体组件类型。</typeparam>
        /// <param name="assetName">登记的预制体资源名。</param>
        /// <returns>名称及类型匹配的独立列表；缺失时为空。</returns>
        /// <exception cref="ArgumentNullException">资源名为 null。</exception>
        public List<T> GetViews<T>(string assetName) where T : View
        {
            return ViewManager.GetViews<T>(this, assetName);
        }

        /// <summary>
        /// 查询本模块指定类型及派生类型的全部 View 或 Panel。
        /// </summary>
        /// <typeparam name="T">筛选实例的基类或具体组件类型。</typeparam>
        /// <returns>类型匹配的独立列表；缺失时为空。</returns>
        public List<T> GetViews<T>() where T : View
        {
            return ViewManager.GetViews<T>(this);
        }


        /// <summary>复用调用方列表查询本模块指定类型及派生类型的 View 或 Panel，不保留列表原内容。</summary>
        /// <typeparam name="T">筛选实例的基类或具体组件类型。</typeparam>
        /// <param name="results">先清空再写入结果的列表，不能为 null；此入口不保证内部清理过程零分配。</param>
        /// <exception cref="ArgumentNullException">结果列表为 null。</exception>
        public void GetViewsNonAlloc<T>(List<T> results) where T : View
        {
            ViewManager.GetViewsNonAlloc(this, results);
        }

        #endregion
    }
}
