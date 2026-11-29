using System;
using System.Collections.Generic;
using UnityEngine;
using SFS;
using SFS.World;
using SFS.WorldBase;
using SFS.Parts;
using SFS.Parts.Modules;
using MultiplayerSFS.Common;

namespace MultiplayerSFS.Mod
{
    /// <summary>
    /// 远端火箭的平滑显示：按“本机收到包的先后”排时间轴，自适应延迟 + 残差平滑 + 限制外推。
    /// 思路参考 RocketFoundry 的 RemoteMotion。
    /// </summary>
    public class Interpolator : MonoBehaviour
    {
        // 一个采样点。at = 本机收到它的时刻，sender = 对方游戏时间（只用来算间隔）
        struct Sample
        {
            public double at;
            public double sender;
            public NetLocation loc;
            public float rot;
            public float angVel;
        }

        /// <summary>本机单调推进的显示时钟，跟游戏时间同速（时间加速时按倍率放大）。</summary>
        static double clock;
        /// <summary>不随时间加速走的真实时钟，只用来量包间隔。</summary>
        static double realClock;
        static double lastWorldTime = -1.0;   // 上一帧的 world.WorldTime，用来算同源增量
        /// <summary>倍率变一次就加一，各火箭据此重置延迟参数。</summary>
        static int rateGeneration;
        static double lastRate = 1.0;

        /// <summary>当前显示时钟的值，包到达时间都记在这个坐标系里。</summary>
        public static double Now => clock;

        // 给 HUD 用的汇总值，每帧由各火箭累加
        static double statDelaySum;
        static double statJitterSum;
        static double statGapSum;
        static int statCount;
        static double lastDelayMs;
        static double lastJitterMs;
        static double lastGapMs;
        static int lastCount;
        /// <summary>所有远端火箭的平均插值延迟（毫秒）</summary>
        public static double AvgDelayMs => lastDelayMs;
        /// <summary>所有远端火箭的平均抖动（毫秒）</summary>
        public static double AvgJitterMs => lastJitterMs;
        /// <summary>正在插值的远端火箭数量</summary>
        public static int TrackedCount => lastCount;
        /// <summary>平均采样间隔（毫秒），反映对方发包节奏</summary>
        public static double AvgGapMs => lastGapMs;

        // 延迟调节范围：够放两个采样点 + 抖动余量即可，越小越跟手
        const double MinDelay = 0.04;
        const double MaxDelay = 0.45;
        // 最多往前猜 0.25 秒，再久就越猜越离谱
        const double MaxExtrapolation = 0.25;
        // 延迟每秒最多调 0.15 秒，突变会被看到
        const double DelayRiseRate = 0.20;
        const double DelayFallRate = 0.15;
        // 残差回正的时间常数上限：越大越稳但越飘，0.12 是延迟和顺滑的折衷
        const double SmoothMaxSeconds = 0.12;
        // 超过这个误差就当是换了星球/传送，直接跳过去，不做平滑
        const double SnapMetres = 40.0;
        // 缓冲保留上限
        const int Capacity = 32;

        public LocalRocket rocket;

        readonly List<Sample> samples = new List<Sample>(Capacity + 1);
        // 动作类包（油门、分级、零件状态）按到达时间排队执行
        readonly List<(double at, Packet packet)> events = new List<(double, Packet)>(64);

        double delay = MinDelay;
        // 发送方时钟 - 本机时钟。慢慢跟随，不跟着每个包的到达抖动走
        double clockOffset;
        bool hasClockOffset;
        double gapEma = 0.02;       // 发送方采样间隔的滑动平均
        double latEma;              // 收到包时的“旅程时间”平均值（含任意固定偏移，只用来看波动）
        double latDev;              // 旅程时间的偏差，才是真正需要缓冲的抖动
        double starvePeak;          // 最近一次饿死（缓冲见底）缺了多少
        double lastArrival = -1.0;
        double lastSenderTime = double.NaN;
        int seenGeneration = -1;

        bool hasShown;
        double easeLeft;            // 换手后的缓入剩余时间
        Double2 shownPos;           // 上一帧写进场景的世界坐标（km）
        float shownAngle;
        Double2 smoothShift;        // 残差偏移，指数收敛回 0
        float smoothAngleShift;

        // 零件 id -> 上次写进去的 engine_on，没变就不重复写
        readonly Dictionary<int, bool> engineCache = new Dictionary<int, bool>();
        double lastRailSeat = -1.0;
        double seededAt = -100.0;
        Planet lastPlanet;
        double lastSnapLog = -100.0;
        double lastStarveLog = -100.0;
        double starveSince = -1.0;   // 连续饿死的起点，用来兜底自动复位
        double lastStatLog = -100.0;
        /// <summary>每隔 10 秒打一行延迟数据，调参用，嫌吵就关掉</summary>
        public static bool LogStats = true;
        int syncedId = -1;

        public enum InterpolationMode
        {
            Hermite,
            Linear,
            Spherical
        }
        public InterpolationMode interpolationMode = InterpolationMode.Hermite;

        /// <summary>每帧推进一次显示时钟，由 LocalManager.Update 调用。</summary>
        public static void TickClock()
        {
            DrainPending();
            // 先存下上一帧的结果再清零，HUD 读到的才稳定
            if (statCount > 0)
            {
                lastDelayMs = statDelaySum / statCount * 1000.0;
                lastJitterMs = statJitterSum / statCount * 1000.0;
                lastGapMs = statGapSum / statCount * 1000.0;
                lastCount = statCount;
            }
            statDelaySum = 0.0;
            statJitterSum = 0.0;
            statGapSum = 0.0;
            statCount = 0;

            // 播放时钟必须和包里的时间戳同源，否则两边速率一有差就会被当成“抖动”
            double dt = 0.0;
            WorldState world = ClientManager.world;
            if (world != null)
            {
                double now = world.WorldTime;
                if (lastWorldTime >= 0.0 && now > lastWorldTime)
                {
                    dt = now - lastWorldTime;
                    if (dt > 0.5) dt = 0.0;   // 时间发生跳变，这一帧不推进
                }
                lastWorldTime = now;
            }
            else
            {
                dt = Time.unscaledDeltaTime;
                if (dt < 0.0 || dt > 0.5) dt = 0.016;
            }

            // 倍率变了就重置延迟参数
            double rate = 1.0;
            WorldTime wt = WorldTime.main;
            if (wt != null && !wt.realtimePhysics.Value && wt.timewarpSpeed > 1.0)
                rate = wt.timewarpSpeed;

            if (Math.Abs(rate - lastRate) > 0.001)
            {
                lastRate = rate;
                rateGeneration++;
            }

            // 真实时钟只用来打日志节流，不参与任何插值计算
            realClock += Math.Min(Time.unscaledDeltaTime, 0.5f);
            clock += dt;
        }

        /// <summary>换场景时清掉残留的包，时钟本身保持单调。</summary>
        public static void ResetClock()
        {
            lock (pendingLock) pending.Clear();
        }

        // 网络线程收到的包先放这里，主线程每帧取走，避免两边同时改同一个 List
        struct Pending
        {
            public Packet packet;
            public int rocketId;
        }
        static readonly List<Pending> pending = new List<Pending>(256);
        static readonly object pendingLock = new object();

        /// <summary>收到一个包（网络线程调用，只入队不碰主线程数据）。</summary>
        public static void AddPacketToQueue(Packet packet, int rocketId, double senderTime)
        {
            lock (pendingLock)
            {
                pending.Add(new Pending() { packet = packet, rocketId = rocketId });
            }
        }

        /// <summary>主线程每帧把收到的包真正塞进各火箭的缓冲。</summary>
        public static void DrainPending()
        {
            while (true)
            {
                Pending item;
                lock (pendingLock)
                {
                    if (pending.Count == 0) return;
                    item = pending[0];
                    pending.RemoveAt(0);
                }

                if (!LocalManager.syncedRockets.TryGetValue(item.rocketId, out LocalRocket local) || !(local.interpolator is Interpolator interp))
                    continue;
                if (interp.rocket == null)
                    interp.rocket = local;
                interp.syncedId = item.rocketId;

                if (item.packet is Packet_UpdateRocketPrimary primary)
                {
                    interp.AddSample(primary);
                }
                else if (item.packet is Packet_StructureCheck check)
                {
                    // 结构指纹要立刻比对，不能排在延迟队列里
                    interp.HandleStructureCheck(check);
                }
                else
                {
                    interp.events.Add((clock + interp.delay, item.packet));
                }
            }
        }

        void AddSample(Packet_UpdateRocketPrimary packet)
        {
            double now = clock;

            lastArrival = realClock;

            // 用发送方时间戳反推两端时钟差；EMA 很慢，包成串到达也不会把播放速度带偏
            double sender = packet.WorldTime;
            if (double.IsNaN(sender) || double.IsInfinity(sender))
                sender = samples.Count > 0 ? samples[samples.Count - 1].sender + gapEma : now + clockOffset;

            // 采样间隔按发送方时间算，服务端批量转发也不会被量成 0
            if (!double.IsNaN(lastSenderTime))
            {
                double senderGap = sender - lastSenderTime;
                if (senderGap > 0.001 && senderGap < 1.0)
                    gapEma += (senderGap - gapEma) * 0.1;
            }
            lastSenderTime = sender;

            // 旅程时间 = 收到时的本机游戏时间 - 发送方时间；两边同源，暂停也不会误判
            double travel = clock - sender;
            if (latEma == 0.0)
            {
                latEma = travel;
            }
            else
            {
                latEma += (travel - latEma) * 0.02;   // 均值走得很慢，缓慢漂移不算抖动
                latDev += (Math.Abs(travel - latEma) - latDev) * 0.05;
            }

            double measured = sender - now;
            if (!hasClockOffset || Math.Abs(measured - clockOffset) > 1.0)
            {
                clockOffset = measured;
                hasClockOffset = true;
            }
            else
            {
                clockOffset += (measured - clockOffset) * 0.02;
            }

            // 先塞上一帧的冗余样本，丢包时缓冲里也不会缺一段
            // 只认“确实更早、而且没离谱”的，防止对方时钟乱跳把缓冲带坏
            if (packet.HasPrevious && !double.IsNaN(packet.PreviousWorldTime))
            {
                double gapToCurrent = sender - packet.PreviousWorldTime;
                if (gapToCurrent > 0.0 && gapToCurrent < 2.0)
                    InsertSample(packet.PreviousWorldTime, packet.PreviousLocation, packet.PreviousRotation, packet.PreviousAngularVelocity);
            }

            // 发送方时钟万一倒退，就强行接在上一帧后面，保证单调
            if (samples.Count > 0)
            {
                double lastSender = samples[samples.Count - 1].sender;
                if (sender <= lastSender) sender = lastSender + Math.Max(0.001, gapEma);
            }

            InsertSample(sender, packet.Location, packet.Rotation, packet.AngularVelocity);
            TrimBuffer();

            UpdateDelay(now);
        }

        /// <summary>把一个样本按发送方时间插进缓冲，已经有了就丢掉。</summary>
        bool InsertSample(double sender, NetLocation loc, float rot, float angVel)
        {
            if (loc == null) return false;
            if (samples.Count > 0 && sender <= samples[samples.Count - 1].sender) return false;

            Sample sample = new Sample()
            {
                at = clock,
                sender = sender,
                loc = loc,
                rot = rot,
                angVel = angVel,
            };

            int index = samples.Count;
            while (index > 0 && samples[index - 1].sender > sample.sender) index--;
            samples.Insert(index, sample);
            return true;
        }

        void UpdateDelay(double now)
        {
            // 目标 = 两个采样间隔（够插值） + 抖动余量（上限 60ms） + 最近的饿死量（上限 150ms）
            double want = 2.0 * gapEma + 2.0 * Math.Min(latDev, 0.03) + Math.Min(starvePeak, 0.15) + 0.005;
            want = Math.Clamp(want, MinDelay, MaxDelay);

            double step = want > delay ? DelayRiseRate : DelayFallRate;
            double maxStep = step * Time.unscaledDeltaTime;
            delay += Math.Clamp(want - delay, -maxStep, maxStep);
            delay = Math.Clamp(delay, MinDelay, MaxDelay);
        }

        void TrimBuffer()
        {
            while (samples.Count > Capacity) samples.RemoveAt(0);

            // 只保留显示时间点附近的旧样本，太老的没用
            double keepAfter = clock + clockOffset - delay - 1.0;
            while (samples.Count > 2 && samples[0].sender < keepAfter) samples.RemoveAt(0);
        }

        void Update()
        {
            if (rocket?.rocket == null) return;

            bool isOwn = LocalManager.updateAuthority.Contains(syncedId);
            if (isOwn)
            {
                // 自己控制的火箭交给本地物理，绝不写回去，否则会被服务器回包拽着走
                SetBodyType(RigidbodyType2D.Dynamic);
                RunAllEvents();
                samples.Clear();
                hasShown = false;
                return;
            }
            SetBodyType(RigidbodyType2D.Kinematic);

            // 缓冲空的时候先用当前位置起个头；太久没数据就说明没人同步这颗火箭，主动要一份
            if (samples.Count == 0)
            {
                SeedFromCurrent();
                if (clock - seededAt > 2.0)
                {
                    seededAt = clock;
                    ClientManager.RequestResync($"no state for rocket {syncedId}", syncedId);
                }
                return;
            }

            if (seenGeneration != rateGeneration)
            {
                // 时间加速倍率变了，旧延迟没有参考价值，直接推倒重来
                seenGeneration = rateGeneration;
                delay = MinDelay;
                gapEma = 0.02;
                latEma = 0.0;
                latDev = 0.0;
                starvePeak = 0.0;
            }

            starvePeak = Math.Max(0.0, starvePeak - 0.4 * Time.unscaledDeltaTime);
            UpdateDelay(clock);

            // 播放指针走在发送方时间轴上，速度恒为 1 倍，不受到达抖动影响
            double renderTime = clock + clockOffset - delay;
            Sample newest = samples[samples.Count - 1];
            Double2 pos;
            Double2 vel;
            float rot;
            float angVel;
            bool snapped = false;

            if (renderTime >= newest.sender)
            {
                // 缓冲见底：先把饿死量记下来，延迟下一帧会往上抬
                double missing = renderTime - newest.sender;
                starvePeak = Math.Max(starvePeak, missing);
                Extrapolate(newest, Math.Min(missing, MaxExtrapolation), out pos, out vel, out rot, out angVel);

                // 兜底：连续饿死超过 2 秒说明对表已经不可信，直接重新对齐，别一直冻着
                if (starveSince < 0.0) starveSince = clock;
                else if (clock - starveSince > 2.0)
                {
                    ResyncToNewest(newest);
                    starveSince = -1.0;
                }
            }
            else if (renderTime <= samples[0].sender)
            {
                starveSince = -1.0;
                Sample first = samples[0];
                pos = first.loc.position;
                vel = first.loc.velocity;
                rot = first.rot;
                angVel = first.angVel;
            }
            else
            {
                starveSince = -1.0;
                int i = 0;
                while (i + 1 < samples.Count && samples[i + 1].sender <= renderTime) i++;
                Sample a = samples[i];
                Sample b = samples[i + 1];

                // 换星球就别硬插了，直接落到新位置
                if (a.loc.address != b.loc.address)
                {
                    pos = b.loc.position;
                    vel = b.loc.velocity;
                    rot = b.rot;
                    angVel = b.angVel;
                    snapped = true;
                }
                else
                {
                    double span = b.sender - a.sender;
                    double t = span > 1e-6 ? Math.Clamp((renderTime - a.sender) / span, 0.0, 1.0) : 1.0;
                    Interpolate(a, b, t, out pos, out vel, out rot, out angVel);
                }
            }

            statDelaySum += delay;
            statJitterSum += latDev;
            statGapSum += gapEma;
            statCount++;

            ApplySmoothing(ref pos, ref rot, vel, Time.unscaledDeltaTime, out snapped);
            WriteState(pos, vel, rot, angVel);
            RunDueEvents();

            if (snapped) LogSnap();
            if (starvePeak > 0.1) LogStarving();
            if (LogStats && realClock - lastStatLog > 10.0)
            {
                lastStatLog = realClock;
                Debug.Log(
                    $"[Multiplayer] '{rocket?.rocket?.rocketName}' delay={delay * 1000.0:0}ms " +
                    $"gap={gapEma * 1000.0:0}ms jitter={latDev * 1000.0:0}ms buffer={samples.Count}");
            }
        }

        void Interpolate(Sample a, Sample b, double t, out Double2 pos, out Double2 vel, out float rot, out float angVel)
        {
            // Hermite 的切线要用“游戏时间”的间隔，否则速度量纲对不上
            double dtGame = b.sender - a.sender;
            if (!(dtGame > 1e-6) || dtGame > 5.0) dtGame = b.at - a.at;
            if (!(dtGame > 1e-6)) dtGame = 1.0 / 30.0;

            Double2 p0 = a.loc.position;
            Double2 v0 = a.loc.velocity;
            Double2 p1 = b.loc.position;
            Double2 v1 = b.loc.velocity;

            switch (interpolationMode)
            {
                case InterpolationMode.Linear:
                    pos = p0 + (p1 - p0) * t;
                    break;

                case InterpolationMode.Spherical:
                {
                    double smooth = t * t * (3.0 - 2.0 * t);
                    pos = p0 + (p1 - p0) * smooth;
                    break;
                }

                default:
                {
                    double t2 = t * t;
                    double t3 = t2 * t;
                    double h00 = 2.0 * t3 - 3.0 * t2 + 1.0;
                    double h10 = t3 - 2.0 * t2 + t;
                    double h01 = -2.0 * t3 + 3.0 * t2;
                    double h11 = t3 - t2;
                    pos = p0 * h00 + v0 * (h10 * dtGame) + p1 * h01 + v1 * (h11 * dtGame);
                    break;
                }
            }

            vel = v0 + (v1 - v0) * t;
            rot = Mathf.LerpAngle(a.rot, b.rot, (float)t);
            angVel = Mathf.Lerp(a.angVel, b.angVel, (float)t);
        }

        void Extrapolate(Sample newest, double ahead, out Double2 pos, out Double2 vel, out float rot, out float angVel)
        {
            Double2 accel = default;
            if (samples.Count >= 2)
            {
                Sample prev = samples[samples.Count - 2];
                double dt = newest.sender - prev.sender;
                if (dt > 1e-4)
                {
                    accel = (newest.loc.velocity - prev.loc.velocity) * (1.0 / dt);
                    // 加速度限幅，别让单个坏包把火箭甩飞
                    double maxAccel = 0.12; // km/s^2，即 120 m/s^2
                    double mag = accel.magnitude;
                    if (mag > maxAccel) accel = accel * (maxAccel / mag);
                }
            }

            // 快停了就别继续倒着飞
            double along = Double2.Dot(newest.loc.velocity, accel);
            if (along < 0.0)
            {
                double stopAt = -newest.loc.velocity.magnitude * newest.loc.velocity.magnitude / along;
                if (ahead > stopAt) ahead = Math.Max(0.0, stopAt);
            }

            pos = newest.loc.position + newest.loc.velocity * ahead + accel * (0.5 * ahead * ahead);
            vel = newest.loc.velocity + accel * ahead;
            rot = newest.rot + newest.angVel * (float)ahead;
            angVel = newest.angVel;
        }

        int structureMismatch;

        /// <summary>比对零件/分级指纹，连续三次对不上就重新拉整条火箭</summary>
        void HandleStructureCheck(Packet_StructureCheck packet)
        {
            if (packet.Hash == 0 || rocket == null) return;

            if (rocket.StructureHash() == packet.Hash)
            {
                structureMismatch = 0;
                return;
            }

            if (++structureMismatch < 3) return;   // 分裂瞬间会短暂不一致，给几次机会
            structureMismatch = 0;
            ClientManager.RequestResync($"structure mismatch (rocket {packet.RocketId})", packet.RocketId);
        }

        /// <summary>彻底对不上表时，直接落到最新一帧上重新开始。</summary>
        void ResyncToNewest(Sample newest)
        {
            samples.Clear();
            samples.Add(newest);
            delay = MinDelay;
            gapEma = 0.02;
            latEma = 0.0;
            latDev = 0.0;
            starvePeak = 0.0;
            hasClockOffset = false;
            hasShown = false;
            smoothShift = default;
            smoothAngleShift = 0f;
            easeLeft = 2.0;
        }

        /// <summary>用火箭当前真实姿态当第一个采样点。</summary>
        void SeedFromCurrent()
        {
            Rocket r = rocket.rocket;
            if (r == null || r.rb2d == null || r.location.Value == null) return;

            Location loc = r.location.Value;
            float rot = r.rb2d.transform.eulerAngles.z;
            samples.Add(new Sample()
            {
                at = clock,
                sender = double.NaN,
                loc = new NetLocation(loc.position, loc.velocity, loc.planet != null ? loc.planet.codeName : ""),
                rot = rot,
                angVel = r.rb2d.angularVelocity,
            });
            delay = MinDelay;
            lastArrival = -1.0;
            hasClockOffset = false;   // 等第一个真包到了再重新对表
            seededAt = clock;

            // 从玩家眼前这个姿态开始，慢慢滑向插值目标，别一帧跳过去
            shownPos = loc.position;
            shownAngle = rot;
            smoothShift = default;
            smoothAngleShift = 0f;
            hasShown = true;
            easeLeft = 2.5;
        }

        /// <summary>把目标位置和上一帧实际显示的位置之间的差，摊到后面几帧里慢慢抹平。</summary>
        void ApplySmoothing(ref Double2 pos, ref float rot, Double2 vel, double dt, out bool snapped)
        {
            snapped = false;
            if (!hasShown || dt <= 0.0)
            {
                hasShown = true;
                shownPos = pos;
                shownAngle = rot;
                smoothShift = default;
                smoothAngleShift = 0f;
                return;
            }

            // 上一帧画在哪、这一帧该画在哪，两者的差就是需要抹掉的量
            Double2 error = shownPos - pos;
            double errLen = error.magnitude;
            float angleError = Mathf.DeltaAngle(shownAngle, rot) * Mathf.Deg2Rad;

            // 误差大到不可能是网络抖动，直接跳过去。换手期间放宽到 2km
            double snapDist = Math.Max(SnapMetres / 1000.0, vel.magnitude * dt * 3.0);
            if (easeLeft > 0.0) snapDist = Math.Max(snapDist, 2.0);

            if (errLen > snapDist)
            {
                snapped = true;
                smoothShift = default;
                smoothAngleShift = 0f;
                easeLeft = 0.0;
            }
            else
            {
                // 平滑常数跟着包间隔走，最多 0.12 秒：既压住包边界的微跳，又不拖慢跟随
                double tau = Math.Clamp(gapEma * 0.5, 0.03, SmoothMaxSeconds);
                if (easeLeft > 0.0) tau = 1.0;   // 换手时用更长的收敛时间
                double keep = Math.Exp(-dt / tau);

                if (easeLeft > 0.0 && errLen > 1e-9)
                {
                    // 换手时限制每帧最多挪多少，宁可滑几秒也不要瞬移
                    double maxMove = Math.Max(0.04, vel.magnitude * 0.5) * dt;
                    double move = errLen * (1.0 - keep);
                    if (move > maxMove) keep = 1.0 - maxMove / errLen;
                    easeLeft -= dt;
                    if (errLen < 0.00025 && Math.Abs(angleError) < 0.01) easeLeft = 0.0;
                }

                smoothShift = error * keep;
                smoothAngleShift = angleError * (float)keep;
            }

            pos += smoothShift;
            rot += smoothAngleShift * Mathf.Rad2Deg;

            shownPos = pos;
            shownAngle = rot;
        }

        void WriteState(Double2 pos, Double2 vel, float rot, float angVel)
        {
            Rocket r = rocket.rocket;
            if (r == null || r.rb2d == null) return;

            Planet planet = ResolvePlanet();
            if (planet == null) return;

            // 传输/插值出来的坐标必须干净，否则会把渲染器搞黑
            if (!IsFinite(pos) || !IsFinite(vel)) return;
            if (Math.Abs(pos.x) > 1e9 || Math.Abs(pos.y) > 1e9) return;

            r.rb2d.transform.eulerAngles = new Vector3(0f, 0f, rot);
            r.rb2d.angularVelocity = angVel;

            double time = WorldTime.main != null ? WorldTime.main.worldTime : 0.0;
            Location loc = new Location(time, planet, pos, vel);

            // 视觉位置每帧都写，保证画面连续
            I_Physics physics = r as I_Physics;
            if (physics != null)
            {
                physics.LocalPosition = WorldView.ToLocalPosition(pos);
                physics.LocalVelocity = WorldView.ToLocalVelocity(vel);
            }

            if (!r.physics.PhysicsMode)
            {
                // 非物理模式只需要偶尔把 location 设回去（会重算整条轨道，很贵）
                Location current = r.location.Value;
                double deviation = current != null ? (current.position - pos).magnitude : double.MaxValue;
                bool planetChanged = lastPlanet != null && current != null && current.planet != lastPlanet;
                if (planetChanged || deviation > 0.25 || clock - lastRailSeat > 0.1)
                {
                    r.physics.SetLocationAndState(loc, false);
                    lastRailSeat = clock;
                    lastPlanet = planet;
                }
            }
        }

        Planet ResolvePlanet()
        {
            string address = samples[samples.Count - 1].loc.address;
            if (string.IsNullOrEmpty(address))
                return Base.planetLoader.spaceCenter.Planet;
            try
            {
                return address.GetPlanet();
            }
            catch
            {
                return lastPlanet ?? Base.planetLoader.spaceCenter.Planet;
            }
        }

        static bool IsFinite(Double2 v)
        {
            return !double.IsNaN(v.x) && !double.IsNaN(v.y) && !double.IsInfinity(v.x) && !double.IsInfinity(v.y);
        }

        void SetBodyType(RigidbodyType2D type)
        {
            Rocket r = rocket.rocket;
            if (r == null || r.rb2d == null) return;
            if (r.rb2d.bodyType == type) return;   // 只在需要时改，避免每帧改动刚体

            r.rb2d.bodyType = type;
            r.rb2d.interpolation = RigidbodyInterpolation2D.None;
            if (type == RigidbodyType2D.Kinematic) r.rb2d.velocity = Vector2.zero;
        }

        void RunDueEvents()
        {
            for (int i = events.Count - 1; i >= 0; i--)
            {
                if (events[i].at > clock) continue;
                RunPacket(events[i].packet);
                events.RemoveAt(i);
            }
        }

        void RunAllEvents()
        {
            for (int i = 0; i < events.Count; i++) RunPacket(events[i].packet);
            events.Clear();
        }

        /// <summary>刚建出来/刚拿到控制权时清空缓冲，用这个姿态直接落位。</summary>
        public void Reset(int rocketId, Packet_UpdateRocketPrimary seed)
        {
            syncedId = rocketId;
            samples.Clear();
            events.Clear();
            engineCache.Clear();   // 重建后要重新推一遍引擎状态
            delay = MinDelay;
            gapEma = 0.02;
            latEma = 0.0;
            latDev = 0.0;
            starvePeak = 0.0;
            lastArrival = -1.0;
            hasClockOffset = false;
            hasShown = false;
            smoothShift = default;
            smoothAngleShift = 0f;

            if (seed == null) return;
            samples.Add(new Sample()
            {
                at = clock,
                sender = seed.WorldTime,
                loc = seed.Location,
                rot = seed.Rotation,
                angVel = seed.AngularVelocity,
            });
            WriteState(seed.Location.position, seed.Location.velocity, seed.Rotation, seed.AngularVelocity);
            hasShown = true;
            shownPos = seed.Location.position;
            shownAngle = seed.Rotation;
        }

        /// <summary>网络真扛不住的时候，隔几秒打一行日志，方便排查是谁的问题</summary>
        void LogStarving()
        {
            if (realClock - lastStarveLog < 5.0) return;
            lastStarveLog = realClock;
            double newestAhead = samples.Count > 0 ? samples[samples.Count - 1].sender - clock : double.NaN;
            Debug.LogWarning(
                $"[Multiplayer] Remote rocket '{rocket?.rocket?.rocketName}' buffer starved: " +
                $"delay={delay:0.000}s gap={gapEma:0.000}s latDev={latDev:0.000}s missing={starvePeak:0.000}s " +
                $"samples={samples.Count} offset={clockOffset:0.000} newestAhead={newestAhead:0.000} trim={ClientManager.clockTrim:0.0000}");
        }

        void LogSnap()
        {
            if (clock - lastSnapLog < 2.0) return;
            lastSnapLog = clock;
            Debug.LogWarning($"[Multiplayer] Remote rocket '{rocket?.rocket?.rocketName}' snapped: gap too large to smooth.");
        }

        void RunPacket(Packet packet)
        {
            switch (packet.Type)
            {
                case PacketType.UpdateRocketSecondary:
                    OnPacket_UpdateRocketSecondary(packet as Packet_UpdateRocketSecondary);
                    break;
                case PacketType.DestroyPart:
                    OnPacket_DestroyPart(packet as Packet_DestroyPart);
                    break;
                case PacketType.UpdateStaging:
                    OnPacket_UpdateStaging(packet as Packet_UpdateStaging);
                    break;
                case PacketType.UpdatePart_EngineModule:
                    OnPacket_UpdatePart_EngineModule(packet as Packet_UpdatePart_EngineModule);
                    break;
                case PacketType.UpdatePart_WheelModule:
                    OnPacket_UpdatePart_WheelModule(packet as Packet_UpdatePart_WheelModule);
                    break;
                case PacketType.UpdatePart_BoosterModule:
                    OnPacket_UpdatePart_BoosterModule(packet as Packet_UpdatePart_BoosterModule);
                    break;
                case PacketType.UpdatePart_ParachuteModule:
                    OnPacket_UpdatePart_ParachuteModule(packet as Packet_UpdatePart_ParachuteModule);
                    break;
                case PacketType.UpdatePart_MoveModule:
                    OnPacket_UpdatePart_MoveModule(packet as Packet_UpdatePart_MoveModule);
                    break;
                case PacketType.UpdatePart_ResourceModule:
                    OnPacket_UpdatePart_ResourceModule(packet as Packet_UpdatePart_ResourceModule);
                    break;
                case PacketType.UpdatePartHeat:
                    OnPacket_UpdatePartHeat(packet as Packet_UpdatePartHeat);
                    break;
                default:
                    Debug.LogError($"Invalid packet type used in interpolator: {packet.Type}");
                    break;
            }
        }

        void OnPacket_UpdateRocketSecondary(Packet_UpdateRocketSecondary packet)
        {
            Arrowkeys arrowkeys = rocket.rocket.arrowkeys;
            arrowkeys.turnAxis.Value = packet.Input_Turn;
            arrowkeys.rawArrowkeysAxis.Value = packet.Input_Raw;
            arrowkeys.horizontalAxis.Value = packet.Input_Horizontal;
            arrowkeys.verticalAxis.Value = packet.Input_Vertical;
            arrowkeys.rcs.Value = packet.RCS;
            rocket.rocket.throttle.throttlePercent.Value = packet.ThrottlePercent;
            rocket.rocket.throttle.throttleOn.Value = packet.ThrottleOn;
            if (ClientManager.world.rockets.TryGetValue(packet.RocketId, out RocketState state))
            {
                foreach (KeyValuePair<int, PartState> kvp in state.parts)
                {
                    if (!kvp.Value.part.TOGGLE_VARIABLES.TryGetValue("engine_on", out bool engineOn)) continue;
                    // 状态没变就别再遍历模块，50Hz 全量刷很费
                    if (engineCache.TryGetValue(kvp.Key, out bool prev) && prev == engineOn) continue;
                    engineCache[kvp.Key] = engineOn;

                    if (rocket.parts.TryGetValue(kvp.Key, out Part part))
                    {
                        foreach (EngineModule engine in part.GetModules<EngineModule>())
                        {
                            engine.engineOn.Value = engineOn;
                        }
                    }
                }
            }
        }

        void OnPacket_DestroyPart(Packet_DestroyPart packet)
        {
            if (rocket.parts.TryGetValue(packet.PartId, out Part localPart) && localPart != null)
            {
                LocalManager.TrueDestructionReason = packet.Reason;
                localPart.DestroyPart(false, true, LocalManager.CustomDestructionReason);
                return;
            }

            // 要销毁的零件本地根本没有，说明结构早就错位了
            ClientManager.RequestResync($"missing part {packet.PartId} to destroy", packet.RocketId);
        }

        void OnPacket_UpdateStaging(Packet_UpdateStaging packet)
        {
            rocket.rocket.staging.ClearStages(false);
            foreach (StageState stage in packet.Stages)
            {
                List<Part> stageParts = new List<Part>();
                foreach (int id in stage.partIDs)
                {
                    if (rocket.parts.TryGetValue(id, out Part part) && part != null)
                        stageParts.Add(part);
                }
                rocket.rocket.staging.InsertStage(new Stage(stage.stageID, stageParts), false);
            }
        }

        void OnPacket_UpdatePart_EngineModule(Packet_UpdatePart_EngineModule packet)
        {
            if (rocket.parts.TryGetValue(packet.PartId, out Part part))
            {
                EngineModule[] modules = part.GetModules<EngineModule>();
                if (modules.Length > 1)
                    Debug.LogWarning($"OnPacket_UpdatePart_EngineModule: Found multiple engine modules on part \"{part.Name}\".");
                if (modules.Length > 0) modules[0].engineOn.Value = packet.EngineOn;
            }
        }

        void OnPacket_UpdatePart_WheelModule(Packet_UpdatePart_WheelModule packet)
        {
            if (rocket.parts.TryGetValue(packet.PartId, out Part part))
            {
                WheelModule[] modules = part.GetModules<WheelModule>();
                if (modules.Length > 1)
                    Debug.LogWarning($"OnPacket_UpdatePart_WheelModule: Found multiple wheel modules on part \"{part.Name}\".");
                if (modules.Length > 0) modules[0].on.Value = packet.WheelOn;
            }
        }

        void OnPacket_UpdatePart_BoosterModule(Packet_UpdatePart_BoosterModule packet)
        {
            if (rocket.parts.TryGetValue(packet.PartId, out Part part))
            {
                BoosterModule[] modules = part.GetModules<BoosterModule>();
                if (modules.Length > 1)
                    Debug.LogWarning($"OnPacket_UpdatePart_BoosterModule: Found multiple booster modules on part \"{part.Name}\".");
                if (modules.Length == 0) return;
                modules[0].boosterPrimed.Value = packet.Primed;
                modules[0].throttle_Out.Value = packet.Throttle;
                modules[0].fuelPercent.Value = packet.FuelPercent;
            }
        }

        void OnPacket_UpdatePart_ParachuteModule(Packet_UpdatePart_ParachuteModule packet)
        {
            if (rocket.parts.TryGetValue(packet.PartId, out Part part))
            {
                ParachuteModule[] modules = part.GetModules<ParachuteModule>();
                if (modules.Length > 1)
                    Debug.LogWarning($"OnPacket_UpdatePart_ParachuteModule: Found multiple parachute modules on part \"{part.Name}\".");
                if (modules.Length == 0) return;
                modules[0].state.Value = packet.State;
                modules[0].targetState.Value = packet.TargetState;
            }
        }

        void OnPacket_UpdatePart_MoveModule(Packet_UpdatePart_MoveModule packet)
        {
            if (rocket.parts.TryGetValue(packet.PartId, out Part part))
            {
                MoveModule[] modules = part.GetModules<MoveModule>();
                if (modules.Length > 1)
                    Debug.LogWarning($"OnPacket_UpdatePart_MoveModule: Found multiple move modules on part \"{part.Name}\".");
                if (modules.Length == 0) return;
                modules[0].time.Value = packet.Time;
                modules[0].targetTime.Value = packet.TargetTime;
            }
        }

        void OnPacket_UpdatePartHeat(Packet_UpdatePartHeat packet)
        {
            if (packet.PartIds == null || packet.Temperatures == null) return;

            int count = Math.Min(packet.PartIds.Count, packet.Temperatures.Count);
            for (int i = 0; i < count; i++)
            {
                if (!rocket.parts.TryGetValue(packet.PartIds[i], out Part part) || part == null) continue;
                HeatModule[] modules = part.GetModules<HeatModule>();
                if (modules.Length == 0) continue;
                modules[0].Temperature = packet.Temperatures[i];
            }
        }

        void OnPacket_UpdatePart_ResourceModule(Packet_UpdatePart_ResourceModule packet)
        {
            foreach (int partId in packet.PartIds)
            {
                if (rocket.parts.TryGetValue(partId, out Part part))
                {
                    ResourceModule[] modules = part.GetModules<ResourceModule>();
                    if (modules.Length > 1)
                        Debug.LogWarning($"OnPacket_UpdatePart_ResourceModule: Found multiple resource modules on part \"{part.Name}\".");
                    if (modules.Length > 0) modules[0].resourcePercent.Value = packet.ResourcePercent;
                }
            }
        }
    }
}
