using System.Collections.Generic;
using UnityEngine;

namespace MiyakoCarryService.Client.Datas
{
    public abstract class ObstacleData : TriggerData
    {
        public bool IsActiveObstacle { get; private set; } = true;
        public void SetObstacle(bool active) => IsActiveObstacle = active;

        // 保留原障碍盒的局部尺寸和朝向，只进行只读几何运算。
        internal readonly struct Area
        {
            private readonly Matrix4x4 _inverse;
            private readonly Vector3 _half, _x, _y, _z, _extent;
            internal readonly Vector3 Center;
            internal readonly bool Wire;
            internal readonly bool Toxic;
            internal readonly bool Minefield;
            private readonly bool _borderOnly;
            internal bool AllowBackOut => _borderOnly;
            private readonly Vector3 _physical;
            private readonly float _bodyOffset;
            private readonly BoxCollider _sheared;
            internal Vector3 Extent => _extent;

            internal static Area WorldBody(Vector3 center, Vector3 size, bool wire, bool toxic = false) =>
                new(Matrix4x4.identity, center, size, wire, body: true, toxic: toxic);

            internal static Vector3 MinePadding(Vector3 scale) => new(
                Mathf.Max(1.25f, Mathf.Abs(scale.x) * 0.3f), Mathf.Max(1f, Mathf.Abs(scale.y)) * 0.05f,
                Mathf.Max(1.25f, Mathf.Abs(scale.z) * 0.05f));

            internal static Area BorderBox(BoxCollider box, EFT.Interactive.SniperFiringZone sniper = null)
            {
                var transform = box.transform;
                var matrix = transform.localToWorldMatrix;
                var scale = Abs(transform.lossyScale);
                var mine = sniper == null;
                var padding = mine ? MinePadding(scale) : new Vector3(1f, 0.05f, 1f);
                var x = matrix.MultiplyVector(Vector3.right).normalized;
                var y = matrix.MultiplyVector(Vector3.up).normalized;
                var z = matrix.MultiplyVector(Vector3.forward).normalized;
                if (Mathf.Abs(Vector3.Dot(x, z)) > 0.01f || Mathf.Abs(Vector3.Dot(x, y)) > 0.01f || Mathf.Abs(Vector3.Dot(y, z)) > 0.01f)
                {
                    return new Area(Matrix4x4.identity, box.bounds.center, box.bounds.size, false, sniper, sheared: box, mine: mine, margin: padding);
                }
                // 旋转与尺寸分离，避免缩小的碰撞盒同时缩掉制动余量。
                return new Area(Matrix4x4.Rotate(transform.rotation), transform.TransformPoint(box.center), Vector3.Scale(box.size, scale),
                    false, sniper, mine: mine, margin: padding);
            }

            internal readonly EFT.Interactive.SniperFiringZone Sniper;

            internal Area(Matrix4x4 matrix, Vector3 center, Vector3 size, bool wire, EFT.Interactive.SniperFiringZone sniper = null, bool borderOnly = false,
                bool body = false, BoxCollider sheared = null, bool toxic = false, bool mine = false, Vector3? margin = null)
            {
                Center = center;
                Wire = wire;
                Toxic = wire && toxic;
                Minefield = mine;
                _borderOnly = wire || borderOnly || mine;
                _bodyOffset = body ? 0.9f : 0f;
                _sheared = sheared;
                _physical = size * 0.5f;
                Sniper = sniper;
                var padding = body ? (wire ? 0.3f : 0.5f) : 0f;
                _half = _physical + (margin ?? (body ? new Vector3(padding, 0.95f, padding) : new Vector3(0.3f, 0.05f, 0.05f)));
                _inverse = matrix.inverse;
                _x = matrix.MultiplyVector(Vector3.right * _half.x);
                _y = matrix.MultiplyVector(Vector3.up * _half.y);
                _z = matrix.MultiplyVector(Vector3.forward * _half.z);
                _extent = Abs(_x) + Abs(_y) + Abs(_z);
            }

            private static Vector3 Abs(Vector3 v) => new(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

            internal static Area FromWire(Vector3 a, Vector3 b)
            {
                var dir = b - a;
                dir.y = 0f;
                var length = dir.magnitude;
                var rotation = Quaternion.LookRotation(length > 0.001f ? dir / length : Vector3.forward);
                return new Area(Matrix4x4.Rotate(rotation), (a + b) * 0.5f, new Vector3(0.2f, 1.8f, length + 0.3f), false);
            }

            private static bool Clip(float a, float b, float half, ref float enter, ref float leave)
            {
                if (a == b)
                {
                    return Mathf.Abs(a) < half;
                }

                var t1 = (-half - a) / (b - a);
                var t2 = (half - a) / (b - a);
                enter = Mathf.Max(enter, Mathf.Min(t1, t2));
                leave = Mathf.Min(leave, Mathf.Max(t1, t2));
                return enter < leave;
            }

            internal bool Intersect(Vector3 from, Vector3 to, out float enter, out float leave)
            {
                enter = 0f;
                leave = 1f;
                if (_sheared != null && _sheared.enabled && _sheared.gameObject.activeInHierarchy)
                {
                    var bounds = _sheared.bounds;
                    var clearance = Mathf.Max(_half.y - _physical.y, Mathf.Max(_half.x - _physical.x, _half.z - _physical.z)) + 0.2f;
                    bounds.Expand(2f * clearance);
                    var span = to - from;
                    if (!bounds.Contains(from) && (!bounds.IntersectRay(new Ray(from, span), out var near) || near > span.magnitude))
                    {
                        return false;
                    }

                    var count = Mathf.Max(1, Mathf.CeilToInt(span.magnitude / 0.4f));
                    for (var i = 0; i <= count; i++)
                    {
                        var foot = Vector3.Lerp(from, to, (float)i / count);
                        if ((_sheared.ClosestPoint(foot) - foot).sqrMagnitude > clearance * clearance)
                        {
                            continue;
                        }

                        enter = leave = (float)i / count;
                        return true;
                    }
                    return false;
                }
                var a = from - Center + Vector3.up * _bodyOffset;
                var b = to - Center + Vector3.up * _bodyOffset;
                if (Mathf.Min(a.x, b.x) > _extent.x || Mathf.Max(a.x, b.x) < -_extent.x
                    || Mathf.Min(a.z, b.z) > _extent.z || Mathf.Max(a.z, b.z) < -_extent.z
                    || Mathf.Min(a.y, b.y) > _extent.y || Mathf.Max(a.y, b.y) < -_extent.y)
                {
                    return false;
                }

                a = _inverse.MultiplyVector(a);
                b = _inverse.MultiplyVector(b);
                return Clip(a.x, b.x, _half.x, ref enter, ref leave) && Clip(a.z, b.z, _half.z, ref enter, ref leave)
                    && Clip(a.y, b.y, _half.y, ref enter, ref leave);
            }

            // 出生在危险区内时允许沿同侧向外移动，不能把一次穿过整个盒子的路线当作脱困。
            internal bool MovingOut(Vector3 from, Vector3 to)
            {
                if (_sheared != null || Sniper != null || _bodyOffset > 0f && !Wire)
                {
                    return false;
                }

                var a = _inverse.MultiplyVector(from - Center + Vector3.up * _bodyOffset);
                var b = _inverse.MultiplyVector(to - Center + Vector3.up * _bodyOffset);
                if (Mathf.Abs(a.x) >= _half.x || Mathf.Abs(a.y) >= _half.y || Mathf.Abs(a.z) >= _half.z)
                {
                    return false;
                }

                if (from == to)
                {
                    return false;
                }

                if (Minefield)
                {
                    return MineGain(from, to) > 0.005f;
                }

                if (_borderOnly)
                {
                    return (from - to).sqrMagnitude <= 9f && Mathf.Abs(from.y - to.y) <= 0.5f
                    && (Outward(a.x, b.x, _physical.x, _half.x) || Outward(a.z, b.z, _physical.z, _half.z));
                }

                return Vector3.Dot(a, b - a) >= 0f && (Mathf.Abs(b.x) >= _half.x || Mathf.Abs(b.y) >= _half.y || Mathf.Abs(b.z) >= _half.z);
            }

            // 只能从实物外侧向同侧退。斜向跨角时还要保证与实体的净距在整段上递增。
            internal float MineGain(Vector3 from, Vector3 to)
            {
                if (!Minefield || _sheared != null || (from - to).sqrMagnitude > 9f || Mathf.Abs(from.y - to.y) > 0.5f)
                {
                    return 0f;
                }

                var a = _inverse.MultiplyVector(from - Center);
                var b = _inverse.MultiplyVector(to - Center);
                if (Mathf.Abs(a.x) >= _half.x || Mathf.Abs(a.y) >= _half.y || Mathf.Abs(a.z) >= _half.z)
                {
                    return 0f;
                }

                var dx = a.x - Mathf.Clamp(a.x, -_physical.x, _physical.x);
                var dz = a.z - Mathf.Clamp(a.z, -_physical.z, _physical.z);
                var distance = Mathf.Sqrt(dx * dx + dz * dz);
                return distance > 0f ? (dx * (b.x - a.x) + dz * (b.z - a.z)) / distance : 0f;
            }

            internal static bool Outward(float start, float end, float physical, float padded) =>
                Mathf.Abs(start) > physical && Mathf.Abs(start) < padded && (start > 0f ? end > padded : end < -padded);

            internal bool NearToxic(Vector3 feet)
            {
                if (!Toxic)
                {
                    return false;
                }

                var delta = feet + Vector3.up * _bodyOffset - Center;
                if (Mathf.Abs(delta.y) > _extent.y + 0.65f)
                {
                    return false;
                }

                var dx = Mathf.Max(0f, Mathf.Abs(delta.x) - _extent.x);
                var dz = Mathf.Max(0f, Mathf.Abs(delta.z) - _extent.z);
                return dx * dx + dz * dz <= 16f;
            }

            internal List<Vector3> Outer(float y, float margin)
            {
                var dx = _extent.x + margin;
                var dz = _extent.z + margin;
                return [new(Center.x - dx, y, Center.z - dz), new(Center.x + dx, y, Center.z - dz),
                    new(Center.x + dx, y, Center.z + dz), new(Center.x - dx, y, Center.z + dz)];
            }

            internal List<Vector3> Section(float height)
            {
                var points = new List<Vector3>(6);
                var center = Center - Vector3.up * _bodyOffset;
                void Slice(Vector3 edge, Vector3 u, Vector3 v)
                {
                    if (Mathf.Abs(edge.y) < 0.00001f)
                    {
                        return;
                    }

                    for (var i = -1; i <= 1; i += 2)
                    {
                        for (var j = -1; j <= 1; j += 2)
                        {
                            var p = center + i * u + j * v;
                            var t = (height - p.y) / edge.y;
                            if (Mathf.Abs(t) > 1f)
                            {
                                continue;
                            }

                            p += edge * t;
                            if (!points.Contains(p))
                            {
                                points.Add(p);
                            }
                        }
                    }
                }
                Slice(_x, _y, _z);
                Slice(_y, _x, _z);
                Slice(_z, _x, _y);
                if (points.Count < 3)
                {
                    return points;
                }

                var pivot = Vector3.zero;
                foreach (var p in points)
                {
                    pivot += p;
                }

                pivot /= points.Count;
                points.Sort((a, b) => Mathf.Atan2(a.z - pivot.z, a.x - pivot.x).CompareTo(Mathf.Atan2(b.z - pivot.z, b.x - pivot.x)));
                for (var i = 0; i < points.Count; i++)
                {
                    points[i] += (points[i] - pivot).normalized * 0.12f;
                }

                return points;
            }
        }
    }
}
