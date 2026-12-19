using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace GTagPC
{
    /// <summary>
    /// Keyboard + mouse controls for Gorilla Tag.
    /// Only active while offline or in a PRIVATE (code) room; it pauses itself in public lobbies.
    /// Everything game-specific is found via reflection so it survives class renames
    /// (GorillaLocomotion.Player -> GorillaLocomotion.GTPlayer, etc.).
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "local.gtagpc.controls";
        public const string Name = "GTag PC Controls";
        public const string Version = "1.0.0";

        // ---- config ----
        ConfigEntry<float> _walkSpeed, _sprintMult, _jumpForce, _mouseSens, _handReach, _handRest;
        ConfigEntry<KeyCode> _menuKey, _cursorKey, _toggleKey, _flyKey;
        ConfigEntry<bool> _enabledOnStart;

        // ---- state ----
        bool _enabled, _showMenu = true, _flying, _cursorLocked;
        float _yaw, _pitch;
        string _status = "Starting…";
        float _nextScan;

        // ---- game handles (reflection) ----
        Component _player;
        Rigidbody _rb;
        Transform _head;          // camera / head transform
        Transform _body;          // the object we rotate for yaw
        Transform _leftHand, _rightHand;
        object _inputPoller;
        Type _photon;

        void Awake()
        {
            _walkSpeed  = Config.Bind("Movement", "WalkSpeed", 6f, "Base WASD speed (m/s).");
            _sprintMult = Config.Bind("Movement", "SprintMultiplier", 1.8f, "Speed multiplier while holding Shift.");
            _jumpForce  = Config.Bind("Movement", "JumpForce", 6.5f, "Upward velocity applied on Space.");
            _mouseSens  = Config.Bind("Camera", "MouseSensitivity", 2.0f, "Mouse look sensitivity.");
            _handReach  = Config.Bind("Hands", "ReachDistance", 0.75f, "How far a hand extends when clicked.");
            _handRest   = Config.Bind("Hands", "RestDistance", 0.35f, "Hand distance from the head when idle.");
            _menuKey    = Config.Bind("Keys", "Menu", KeyCode.F1, "Show/hide the overlay.");
            _cursorKey  = Config.Bind("Keys", "CursorLock", KeyCode.Tab, "Lock/unlock the mouse cursor.");
            _toggleKey  = Config.Bind("Keys", "ToggleControls", KeyCode.F2, "Turn PC controls on/off.");
            _flyKey     = Config.Bind("Keys", "Noclip/Fly (private only)", KeyCode.F, "Toggle free-fly.");
            _enabledOnStart = Config.Bind("General", "EnabledOnStart", true, "Turn controls on automatically.");
            _enabled = _enabledOnStart.Value;
            Logger.LogInfo($"{Name} {Version} loaded. F1 = menu, F2 = on/off, Tab = mouse lock.");
        }

        // ================================================================== discovery

        void Scan()
        {
            if (_photon == null)
                _photon = FindType("Photon.Pun.PhotonNetwork");

            if (_player == null)
            {
                var pt = FindType("GorillaLocomotion.GTPlayer") ?? FindType("GorillaLocomotion.Player");
                if (pt == null) { _status = "Waiting for game player…"; return; }
                _player = GetStatic(pt, "Instance") as Component ?? FindObjectOfType(pt) as Component;
                if (_player == null) { _status = "Waiting for game player…"; return; }

                _rb = GetMember(_player, "playerRigidBody") as Rigidbody
                      ?? _player.GetComponent<Rigidbody>()
                      ?? _player.GetComponentInParent<Rigidbody>();

                var headCol = GetMember(_player, "headCollider") as Component;
                _head = headCol != null ? headCol.transform : Camera.main != null ? Camera.main.transform : null;

                var turn = GetMember(_player, "turnParent");
                _body = turn is GameObject go ? go.transform : turn is Component c ? c.transform : _player.transform;

                _leftHand  = AsTransform(GetMember(_player, "leftControllerTransform") ?? GetMember(_player, "leftHandTransform"));
                _rightHand = AsTransform(GetMember(_player, "rightControllerTransform") ?? GetMember(_player, "rightHandTransform"));

                Logger.LogInfo($"Player found: {pt.FullName} rb={_rb != null} head={_head != null} hands={_leftHand != null}/{_rightHand != null}");
            }

            if (_inputPoller == null)
            {
                var ip = FindType("ControllerInputPoller");
                if (ip != null) _inputPoller = GetStatic(ip, "instance") ?? GetStatic(ip, "Instance");
            }
        }

        /// <summary>True when offline or in a private room. Public lobbies return false.</summary>
        bool InAllowedRoom(out string why)
        {
            why = "offline";
            if (_photon == null) return true;
            try
            {
                bool inRoom = (bool)(GetStatic(_photon, "InRoom") ?? false);
                if (!inRoom) return true;
                var room = GetStatic(_photon, "CurrentRoom");
                bool visible = room != null && (bool)(GetMember(room, "IsVisible") ?? true);
                why = visible ? "PUBLIC lobby" : "private room";
                return !visible;
            }
            catch { why = "unknown room"; return false; }
        }

        // ================================================================== loop

        void Update()
        {
            if (Input.GetKeyDown(_menuKey.Value)) _showMenu = !_showMenu;
            if (Input.GetKeyDown(_toggleKey.Value)) { _enabled = !_enabled; if (!_enabled) SetCursor(false); }
            if (Input.GetKeyDown(_cursorKey.Value)) SetCursor(!_cursorLocked);

            if (Time.unscaledTime >= _nextScan && (_player == null || _photon == null || _inputPoller == null))
            {
                _nextScan = Time.unscaledTime + 1f;
                Scan();
            }

            if (!_enabled) { _status = "Controls OFF (F2)"; return; }
            if (_player == null) return;

            if (!InAllowedRoom(out var why))
            {
                _status = $"Paused: {why}. Join a private code to play.";
                _flying = false;
                if (_rb != null) _rb.useGravity = true;
                SetCursor(false);
                return;
            }
            _status = $"Active ({why})";

            if (Input.GetKeyDown(_flyKey.Value)) _flying = !_flying;

            Look();
            if (Input.GetKeyDown(KeyCode.Space) && !_flying && Grounded())
                _rb.velocity = new Vector3(_rb.velocity.x, _jumpForce.Value, _rb.velocity.z);
        }

        void FixedUpdate()
        {
            if (!_enabled || _player == null || _rb == null || !InAllowedRoom(out _)) return;
            Move();
        }

        void LateUpdate()
        {
            if (!_enabled || _player == null || !InAllowedRoom(out _)) return;
            Hands();
            Buttons();
        }

        // ================================================================== controls

        void Look()
        {
            if (!_cursorLocked || _head == null) return;
            _yaw += Input.GetAxis("Mouse X") * _mouseSens.Value;
            _pitch = Mathf.Clamp(_pitch - Input.GetAxis("Mouse Y") * _mouseSens.Value, -85f, 85f);

            var cam = Camera.main != null ? Camera.main.transform : _head;
            cam.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            if (_head != cam) _head.rotation = cam.rotation;
        }

        Vector3 Flat(Vector3 v) { v.y = 0; return v.sqrMagnitude > 0.0001f ? v.normalized : Vector3.forward; }

        void Move()
        {
            var yawRot = Quaternion.Euler(0, _yaw, 0);
            var fwd = yawRot * Vector3.forward;
            var right = yawRot * Vector3.right;

            var input = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) input += fwd;
            if (Input.GetKey(KeyCode.S)) input -= fwd;
            if (Input.GetKey(KeyCode.D)) input += right;
            if (Input.GetKey(KeyCode.A)) input -= right;
            if (input.sqrMagnitude > 1f) input.Normalize();

            float speed = _walkSpeed.Value * (Input.GetKey(KeyCode.LeftShift) ? _sprintMult.Value : 1f);

            if (_flying)
            {
                _rb.useGravity = false;
                var camFwd = Quaternion.Euler(_pitch, _yaw, 0) * Vector3.forward;
                var v = (Input.GetKey(KeyCode.W) ? camFwd : Vector3.zero) - (Input.GetKey(KeyCode.S) ? camFwd : Vector3.zero)
                        + (Input.GetKey(KeyCode.D) ? right : Vector3.zero) - (Input.GetKey(KeyCode.A) ? right : Vector3.zero);
                if (Input.GetKey(KeyCode.Space)) v += Vector3.up;
                if (Input.GetKey(KeyCode.LeftControl)) v += Vector3.down;
                _rb.velocity = v.normalized * speed;
                return;
            }

            _rb.useGravity = true;
            var vel = _rb.velocity;
            if (input != Vector3.zero || Grounded())
                _rb.velocity = new Vector3(input.x * speed, vel.y, input.z * speed);
        }

        bool Grounded()
        {
            if (_rb == null) return false;
            var origin = _head != null ? _head.position : _rb.position;
            return Physics.Raycast(origin, Vector3.down, 1.6f, ~0, QueryTriggerInteraction.Ignore);
        }

        void Hands()
        {
            if (_head == null) return;
            var look = Quaternion.Euler(_pitch, _yaw, 0);
            PlaceHand(_leftHand,  look, -0.22f, Input.GetMouseButton(0));
            PlaceHand(_rightHand, look,  0.22f, Input.GetMouseButton(1));
        }

        void PlaceHand(Transform hand, Quaternion look, float side, bool reaching)
        {
            if (hand == null) return;
            float dist = reaching ? _handReach.Value : _handRest.Value;
            var target = _head.position + look * new Vector3(side, -0.25f, dist);
            hand.position = Vector3.Lerp(hand.position, target, 0.6f);
            hand.rotation = look;
        }

        /// <summary>Q/E = left/right grip, Z/C = left/right trigger (for grabbing and buttons).</summary>
        void Buttons()
        {
            if (_inputPoller == null) return;
            bool lg = Input.GetKey(KeyCode.Q), rg = Input.GetKey(KeyCode.E);
            bool lt = Input.GetKey(KeyCode.Z), rt = Input.GetKey(KeyCode.C);
            SetMember(_inputPoller, "leftGrab", lg);
            SetMember(_inputPoller, "rightGrab", rg);
            SetMember(_inputPoller, "leftControllerGripFloat", lg ? 1f : 0f);
            SetMember(_inputPoller, "rightControllerGripFloat", rg ? 1f : 0f);
            SetMember(_inputPoller, "leftControllerIndexFloat", lt ? 1f : 0f);
            SetMember(_inputPoller, "rightControllerIndexFloat", rt ? 1f : 0f);
        }

        void SetCursor(bool locked)
        {
            _cursorLocked = locked;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
            if (locked && _head != null)
            {
                var e = (Camera.main != null ? Camera.main.transform : _head).eulerAngles;
                _yaw = e.y; _pitch = e.x > 180 ? e.x - 360 : e.x;
            }
        }

        // ================================================================== overlay

        Rect _win = new Rect(20, 20, 300, 0);

        void OnGUI()
        {
            if (!_showMenu) return;
            _win = GUILayout.Window(0x6A7A, _win, DrawWindow, Name);
        }

        void DrawWindow(int id)
        {
            GUILayout.Label(_status);
            _enabled = GUILayout.Toggle(_enabled, " PC controls enabled (F2)");
            GUILayout.Label($"Fly/noclip: {(_flying ? "ON" : "off")}  ({_flyKey.Value})");
            GUILayout.Space(4);
            GUILayout.Label($"Speed: {_walkSpeed.Value:0.0}");
            _walkSpeed.Value = GUILayout.HorizontalSlider(_walkSpeed.Value, 1f, 20f);
            GUILayout.Label($"Mouse sensitivity: {_mouseSens.Value:0.0}");
            _mouseSens.Value = GUILayout.HorizontalSlider(_mouseSens.Value, 0.2f, 10f);
            GUILayout.Space(4);
            GUILayout.Label("WASD move · Shift sprint · Space jump\nTab lock mouse · LMB/RMB reach hands\nQ/E grip · Z/C trigger · F1 hide");
            GUI.DragWindow();
        }

        // ================================================================== reflection helpers

        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        static Type FindType(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try { t = asm.GetType(fullName, false); } catch { }
                if (t != null) return t;
            }
            return null;
        }

        static object GetStatic(Type t, string name)
        {
            try
            {
                var p = t.GetProperty(name, All | BindingFlags.FlattenHierarchy);
                if (p != null) return p.GetValue(null, null);
                var f = t.GetField(name, All | BindingFlags.FlattenHierarchy);
                return f?.GetValue(null);
            }
            catch { return null; }
        }

        static object GetMember(object o, string name)
        {
            if (o == null) return null;
            try
            {
                for (var t = o.GetType(); t != null; t = t.BaseType)
                {
                    var f = t.GetField(name, All);
                    if (f != null) return f.GetValue(o);
                    var p = t.GetProperty(name, All);
                    if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o, null);
                }
            }
            catch { }
            return null;
        }

        static void SetMember(object o, string name, object value)
        {
            try
            {
                var t = o.GetType();
                var f = t.GetField(name, All);
                if (f != null && f.FieldType == value.GetType()) { f.SetValue(o, value); return; }
                var p = t.GetProperty(name, All);
                if (p != null && p.CanWrite && p.PropertyType == value.GetType()) p.SetValue(o, value, null);
            }
            catch { }
        }

        static Transform AsTransform(object o) =>
            o is Transform t ? t : o is Component c ? c.transform : o is GameObject g ? g.transform : null;
    }
}
