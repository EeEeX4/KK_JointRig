using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace KK_KneeRig
{
    public partial class KneeRigPlugin
    {
        private GameObject _panelShield;
        private bool _cameraHooked;
        private static Rect _screenPanel;
        private static bool _hasPanelRect;

        private static bool PanelContains(Vector2 screenPoint)
        {
            return _hasPanelRect && ShowPanel != null && ShowPanel.Value &&
                _screenPanel.Contains(new Vector2(screenPoint.x, Screen.height - screenPoint.y));
        }

        private sealed class PanelFilter : MonoBehaviour, ICanvasRaycastFilter
        {
            public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
            {
                return PanelContains(screenPoint);
            }
        }

        private void UpdatePanelShield(Rect rect)
        {
            if (!ShowPanel.Value) return;
            if (_panelShield == null)
            {
                _panelShield = new GameObject("KneeRig.PanelInput", typeof(RectTransform), typeof(Canvas));
                DontDestroyOnLoad(_panelShield);
                var canvas = _panelShield.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32767;
                _panelShield.AddComponent<GraphicRaycaster>();
                Image image = _panelShield.AddComponent<Image>();
                image.color = Color.clear;
                image.raycastTarget = true;
                _panelShield.AddComponent<PanelFilter>();
                _panelShield.AddComponent<EventTrigger>();
                CameraHook();
            }
            _screenPanel = rect;
            _hasPanelRect = true;
            if (!_panelShield.activeSelf) _panelShield.SetActive(true);
        }

        private void HidePanelShield()
        {
            if (!_hasPanelRect) return;
            _hasPanelRect = false;
            if (_panelShield != null) _panelShield.SetActive(false);
        }

        private void ReleasePanelShield()
        {
            HidePanelShield();
            if (_panelShield != null) Destroy(_panelShield);
        }

        // Suppress only mouse camera input over the panel. ResetInputAxes would
        // cancel unrelated held shortcuts and movement keys in the player.
        private static bool AllowCameraMouse()
        {
            return !_hasPanelRect || !PanelContains(Input.mousePosition);
        }

        private void CameraHook()
        {
            if (_harmony == null || _cameraHooked) return;
            _cameraHooked = true;
            var prefix = new HarmonyMethod(typeof(KneeRigPlugin), "AllowCameraMouse");
            if (KneeReference.InStudio)
                PatchCameraMouse("Studio.CameraControl", prefix);
            else
            {
                PatchCameraMouse("BaseCameraControl", prefix);
                PatchCameraMouse("BaseCameraControl_Ver2", prefix);
                // StrayTech reads mouse axes only with the cursor locked.
                // Its UpdateCamera also follows and rotates the player.
            }
        }

        private static void PatchCameraMouse(string typeName, HarmonyMethod prefix)
        {
            Type target = typeof(ChaControl).Assembly.GetType(typeName);
            if (target == null) return;
            foreach (string name in new string[] { "InputMouseProc", "InputMouseWheelZoomProc" })
            {
                MethodInfo method = target.GetMethod(name, BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (method == null || method.ReturnType != typeof(bool)) continue;
                try { _harmony.Patch(method, prefix); }
                catch (Exception error) { Log.LogWarning("面板相机输入保护不可用 " + typeName + "." + name + " " + error.Message); }
            }
        }
    }
}
