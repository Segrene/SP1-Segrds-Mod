using System;
using System.Collections;
using System.Reflection;
using UnityEngine;

public partial class FlightHud
{
    StockMarkers stockMarkers;
    Material markerMaterial;
    float nextMarkerRetry;

    // F9는 NGUI 카메라만 끈다. 게임이 갱신한 위젯 중 필요한 것만 Repaint에서 다시 그린다.
    // 카메라, 레이어, 위젯의 활성 상태를 변경하지 않으므로 UI 복귀 시 복원 작업이 없다.
    bool ShowStockMarkers()
    {
        return cfg.KeepMarkers && mainCam != null && GetStatic(pUiHidden) is bool hidden && hidden &&
            HudVisible() && !(GetStatic(pAnyDialogs) is bool dialog && dialog) && !GameMenuOpen();
    }

    StockMarkers Stock
    {
        get
        {
            if (stockMarkers == null)
                stockMarkers = new StockMarkers(FindType("Assets.Scripts.Airport.TargetingScriptFlat"),
                    FindType("Assets.Scripts.Airport.TargetBoxScriptFlat"),
                    FindType("Assets.Scripts.Parts.Targeting.Predictor.PredictorControllerScriptFlat"),
                    FindType("UIWidget"));
            return stockMarkers;
        }
    }

    void DrawStockMarkers()
    {
        if (!ShowStockMarkers() || Time.realtimeSinceStartup < nextMarkerRetry) return;
        try
        {
            if (markerMaterial == null)
                markerMaterial = new Material(Canvas.GetDefaultCanvasMaterial()) { hideFlags = HideFlags.HideAndDontSave };
            FindGui();
            if (panelCamera == null && guiScript != null)
                panelCamera = ((Component)guiScript).GetComponent<Camera>();
            Stock.Draw(markerMaterial, W, H, panelCamera);
        }
        catch (MissingReferenceException) { stockMarkers = null; }
        catch (Exception e)
        {
            nextMarkerRetry = Time.realtimeSinceStartup + 5f;
            Debug.LogWarning("[FlightHUD] Stock markers unavailable: " + e.Message);
        }
    }

    sealed class StockMarkers
    {
        readonly Type ownerType, leadType;
        readonly FieldInfo boxes, boxCamera, sprite, nameLabel, distanceLabel, leadCamera, lead;
        readonly FieldInfo arrow, arrowLabel, lockWarning, dispensers;
        FieldInfo modifier;
        PropertyInfo kind, ammo, armed;
        readonly FieldInfo geometry;
        readonly PropertyInfo texture, visible;
        readonly Buffer vertices, uvs, colors;
        Behaviour owner, predictor;
        float nextFind;

        // NGUI의 BetterList는 배열의 용량과 실제 사용 길이가 다르다.
        sealed class Buffer
        {
            readonly FieldInfo list, buffer, size;
            public Buffer(Type type, string field)
            {
                list = type?.GetField(field, AnyInst);
                buffer = list?.FieldType.GetField("buffer", AnyInst);
                size = list?.FieldType.GetField("size", AnyInst);
            }

            public T[] Read<T>(object data, out int count)
            {
                count = 0;
                object values = list?.GetValue(data);
                if (values == null || !(size?.GetValue(values) is int n) || n <= 0) return null;
                var array = buffer?.GetValue(values) as T[];
                if (array != null && array.Length >= n) count = n;
                return array;
            }
        }

        public StockMarkers(Type controller, Type box, Type predictorType, Type widget)
        {
            ownerType = controller;
            leadType = predictorType;
            boxes = controller?.BaseType?.GetField("_targetBoxes", AnyInst);
            dispensers = controller?.BaseType?.GetField("_countermeasureDispensers", AnyInst);
            arrow = controller?.GetField("_offscreenArrowSprite", AnyInst);
            arrowLabel = controller?.GetField("_offscreenLabel", AnyInst);
            lockWarning = controller?.GetField("_lockWarning", AnyInst);
            boxCamera = box?.GetField("_uiCamera", AnyInst);
            sprite = box?.GetField("_sprite", AnyInst);
            nameLabel = box?.GetField("_nameLabel", AnyInst);
            distanceLabel = box?.GetField("_distanceLabel", AnyInst);
            leadCamera = predictorType?.GetField("_uiCamera", AnyInst);
            lead = predictorType?.GetField("_gunAimReticle", AnyInst);
            geometry = widget?.GetField("geometry", AnyInst);
            texture = widget?.GetProperty("mainTexture", AnyInst);
            visible = widget?.GetProperty("isVisible", AnyInst);
            vertices = new Buffer(geometry?.FieldType, "verts");
            uvs = new Buffer(geometry?.FieldType, "uvs");
            colors = new Buffer(geometry?.FieldType, "cols");
        }

        static bool Active(Behaviour b) => b != null && b.isActiveAndEnabled;

        void FindControllers()
        {
            if ((!Active(owner) || !Active(predictor)) && Time.realtimeSinceStartup >= nextFind)
            {
                nextFind = Time.realtimeSinceStartup + 1f;
                if (!Active(owner) && ownerType != null) owner = FindObjectOfType(ownerType) as Behaviour;
                if (!Active(predictor) && leadType != null) predictor = FindObjectOfType(leadType) as Behaviour;
            }
        }

        // 기본 합산 표시에 사용되는 목록을 그대로 읽는다. 미장착(-1)과 소진(0)을 구분한다.
        public void Counts(out long flares, out long chaff)
        {
            flares = chaff = -1;
            FindControllers();
            if (!Active(owner) || !(dispensers?.GetValue(owner) is IList list)) return;
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i] as Behaviour;
                if (item == null || !item.gameObject.activeInHierarchy) continue;
                Type type = item.GetType();
                if (modifier == null || modifier.DeclaringType != type)
                {
                    modifier = type.GetField("_modifier", AnyInst);
                    kind = modifier?.FieldType.GetProperty("CountermeasureType", AnyInst);
                    ammo = type.GetProperty("Ammo", AnyInst);
                    armed = type.GetProperty("IsArmed", AnyInst);
                }
                if (!(GetInst(armed, item) is bool ready && ready) || !(GetInst(ammo, item) is int count)) continue;
                string label = GetInst(kind, modifier?.GetValue(item)) as string;
                if (label == "Flares") flares = Math.Max(0, flares) + Math.Max(0, count);
                if (label == "Chaff") chaff = Math.Max(0, chaff) + Math.Max(0, count);
            }
        }

        public void Draw(Material material, float width, float height, Camera guiCamera)
        {
            if (geometry == null || texture == null) return;
            FindControllers();
            GL.PushMatrix();
            try
            {
                GL.LoadPixelMatrix(0f, width, 0f, height);
                Camera overlay = null;
                if (Active(owner) && boxCamera != null && boxes?.GetValue(owner) is IList list)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var box = list[i] as Behaviour;
                        if (!Active(box) || !boxCamera.DeclaringType.IsInstanceOfType(box)) continue;
                        var camera = boxCamera.GetValue(box) as Camera;
                        if (camera == null || camera.isActiveAndEnabled) continue;
                        overlay = camera;
                        DrawWidget(camera, sprite?.GetValue(box), material);
                        DrawWidget(camera, nameLabel?.GetValue(box), material);
                        DrawWidget(camera, distanceLabel?.GetValue(box), material);
                    }
                }
                if (Active(owner))
                {
                    if (overlay == null && Active(predictor)) overlay = leadCamera?.GetValue(predictor) as Camera;
                    if (overlay == null) overlay = guiCamera;
                    if (overlay != null && !overlay.isActiveAndEnabled)
                    {
                        DrawWidget(overlay, arrow?.GetValue(owner), material);
                        DrawWidget(overlay, arrowLabel?.GetValue(owner), material);
                    }
                }
                if (Active(predictor) && leadCamera?.GetValue(predictor) is Camera ui &&
                    ui != null && !ui.isActiveAndEnabled)
                    DrawWidget(ui, lead?.GetValue(predictor), material);

                // WARNING과 LOCKED가 공유하는 원본 라벨은 타겟 박스나 리드가 없어도 표시된다.
                Camera warningCamera = guiCamera != null ? guiCamera : overlay;
                if (Active(owner) && warningCamera != null && !warningCamera.isActiveAndEnabled)
                    DrawWidget(warningCamera, lockWarning?.GetValue(owner), material);
            }
            finally { GL.PopMatrix(); }
        }

        void DrawWidget(Camera ui, object value, Material material)
        {
            var widget = value as Behaviour;
            if (!Active(widget) || !(GetInst(visible, widget) is bool shown && shown)) return;
            object data = geometry.GetValue(widget);
            if (data == null) return;
            var v = vertices.Read<Vector3>(data, out int n);
            if (n == 0 || n % 4 != 0) return;
            var uv = uvs.Read<Vector2>(data, out int nu);
            var col = colors.Read<Color32>(data, out int nc);
            if (nu != n || nc != n) return;
            var atlas = GetInst(texture, widget) as Texture;
            if (atlas == null) return;
            material.mainTexture = atlas;
            if (!material.SetPass(0)) return;
            Matrix4x4 world = widget.transform.localToWorldMatrix;
            GL.Begin(GL.QUADS);
            try
            {
                for (int i = 0; i < n; i++)
                {
                    Vector3 p = ui.WorldToScreenPoint(world.MultiplyPoint3x4(v[i]));
                    GL.Color(col[i]);
                    GL.TexCoord2(uv[i].x, uv[i].y);
                    GL.Vertex3(p.x, p.y, 0f);
                }
            }
            finally { GL.End(); }
        }
    }
}
