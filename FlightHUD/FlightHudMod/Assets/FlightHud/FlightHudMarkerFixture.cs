#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;

// Test the SP1 widget interface without referencing or packaging NGUI.
public class FlightHudMarkerBase : MonoBehaviour
{
    public readonly List<FlightHudMarkerFixture> _targetBoxes = new List<FlightHudMarkerFixture>();
    public readonly List<FlightHudMarkerFixture> _countermeasureDispensers = new List<FlightHudMarkerFixture>();
}

public class FlightHudMarkerFixture : FlightHudMarkerBase
{
    public bool _hasDynamicInput;
    public FlightHudMarkerFixture PartScript => this;
    public UnityEngine.Object Aircraft { get; set; }

    public class Batch<T>
    {
        public int size = 4;
        public T[] buffer = new T[8];
    }
    public class Quads
    {
        public Batch<Vector3> verts = new Batch<Vector3>();
        public Batch<Vector2> uvs = new Batch<Vector2>();
        public Batch<Color32> cols = new Batch<Color32>();
    }
    public static bool Hidden { get; set; }
    public static bool Dialog { get; set; }
    public FlightHudMarkerFixture CurrentTarget { get; set; }
    public FlightHudMarkerFixture Target { get; set; }
    public object TargetAircraft { get; set; }
    public bool IsDead { get; set; }
    public bool IsLocked { get; set; }
    public bool OutOfFuel { get; set; }
    public bool Fired { get; set; }
    public bool Detonated { get; set; }
    public Camera _uiCamera;
    public Behaviour _sprite, _nameLabel, _distanceLabel, _gunAimReticle;
    public Behaviour _offscreenArrowSprite, _offscreenLabel, _lockWarning;
    public FlightHudMarkerFixture _modifier;
    public string CountermeasureType { get; set; }
    public int Ammo { get; set; }
    public bool IsArmed { get; set; } = true;
    public Quads geometry = new Quads();
    public bool isVisible { get; set; } = true;
    public bool hasVertices => geometry.verts.size > 0;
    public Vector3[] worldCorners
    {
        get
        {
            var result = new Vector3[4];
            for (int i = 0; i < 4; i++) result[i] = transform.TransformPoint(geometry.verts.buffer[i]);
            return result;
        }
    }
    public Texture mainTexture => Texture2D.whiteTexture;
}
#endif
