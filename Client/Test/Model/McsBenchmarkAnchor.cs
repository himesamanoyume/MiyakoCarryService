#if DEBUG
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Model
{
    /// <summary>
    /// 一个测试锚点：被测对象所在的位置，外加"怎么把单位送过去"的参数。
    ///
    /// 来源有两类：
    ///   · 运行时枚举 —— 固定武器（`StationaryWeaponDataMgr`）、战利品点、出生点、撤离点，
    ///     这些可以从 `Location.Instance` / 各 DataMgr 直接拿到坐标；
    ///   · 人工标定 —— 高台阶、窗户、栅栏这类"几何特征"，用配置管理器里的
    ///     「把当前位置标定为锚点」按钮打印出可直接粘贴的 C# 片段。
    ///
    /// <see cref="Approach"/> 是给"特别苛刻的地点"准备的后路：随机放置反复失败时，
    /// 手工钉一个已验证可通行的坐标即可。
    /// </summary>
    internal sealed class McsBenchmarkAnchor
    {
        /// <summary>稳定标识，进日志与报告（形如 `Reserved.HighLedgeTop`）。</summary>
        public string Id;

        /// <summary>被测对象所在的世界坐标。</summary>
        public Vector3 Target;

        /// <summary>
        /// 可选的人工标定接近点。**默认不设**：优先靠"随机 + 重试 + 范围退让"自动找落点，
        /// 只有那个都不行时才用它。
        /// </summary>
        public Vector3? Approach;

        /// <summary>"到位"的判定半径（米）。</summary>
        public float InteractRadius = 3f;

        /// <summary>接近距离区间（米）：放置时把单位丢到目标外的这个环带里，由近到远地退让。</summary>
        public float MinApproachDistance = 15f;
        public float MaxApproachDistance = 20f;

        public McsBenchmarkAnchor(string id, Vector3 target)
        {
            Id = id;
            Target = target;
        }

        /// <summary>链式设置接近距离区间，省掉一堆对象初始化器。</summary>
        public McsBenchmarkAnchor WithApproachDistance(float minDistance, float maxDistance)
        {
            MinApproachDistance = minDistance;
            MaxApproachDistance = maxDistance;
            return this;
        }

        /// <summary>链式设置到位判定半径。</summary>
        public McsBenchmarkAnchor WithInteractRadius(float interactRadius)
        {
            InteractRadius = interactRadius;
            return this;
        }

        /// <summary>链式设置人工标定接近点。</summary>
        public McsBenchmarkAnchor WithApproach(Vector3 approach)
        {
            Approach = approach;
            return this;
        }
    }
}
#endif
