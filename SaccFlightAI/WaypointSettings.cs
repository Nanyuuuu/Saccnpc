using UdonSharp;
using UnityEngine;

namespace SaccFlightAI
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class WaypointSettings : UdonSharpBehaviour
    {
        [Header("飞向本航路点时使用的设置")]
        [Min(0f)] public float Speed = 200f;
        [Tooltip("关闭时导航不施加指定最大过载限制")]
        public bool SpecifyMaxG = false;
        [Min(1f)] public float MaxG = 2f;
        [Tooltip("开启后保持指定俯仰攻角，替代高度控制；可能无法到达航点高度")]
        public bool SpecifyAoA = false;
        [Tooltip("有符号几何俯仰攻角，度；已还原 Sacc 的零升力攻角偏移")]
        [Range(-85f, 85f)] public float AoA = 5f;
        [Header("过点与捕获设置")]
        [Tooltip("勾选后强制严格穿过本航点捕获区（适合门框）；关闭时在折角处自动提前切弯（Fly-By）")]
        public bool FlyOver = false;
        [Tooltip("大于 0 时覆盖全局水平捕获半径（米）")]
        [Min(0f)] public float CustomArriveRadius = 0f;
        [Tooltip("大于 0 时覆盖全局垂直高度容差（米）")]
        [Min(0f)] public float CustomAltTolerance = 0f;
        [Header("飞向本点时设置其他飞机功能状态")]
        [Tooltip("支持 SetBoolOn / SetBoolOff 的功能；不要填写操纵或油门控制器")]
        public UdonSharpBehaviour[] FunctionTargets;
        public bool[] FunctionStates;
        [HideInInspector] public string[] FunctionOnEvents;
        [HideInInspector] public string[] FunctionOffEvents;
    }
}
