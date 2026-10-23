using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(CharacterController))]
public class DebugMovement : MonoBehaviour
{
    public float moveSpeed = 4f;
    public float turnSpeed = 90f;          // degrees per second for keys
    public float mouseSensitivity = 0.1f;  // degrees per pixel of mouse movement

    [Tooltip("Optional: the camera, for looking up/down. Left/right turns the whole player.")]
    public Transform cameraTransform;

    float pitch;
    float verticalVelocity;
    CharacterController controller;

    void Start()
    {
        controller = GetComponent<CharacterController>();
    }

    void Update()
    {
        var kb = Keyboard.current;
        var mouse = Mouse.current;
        if (kb == null) return;

        // Cursor lock: click to capture, Escape to release
        if (mouse != null && mouse.leftButton.wasPressedThisFrame) Cursor.lockState = CursorLockMode.Locked;
        if (kb.escapeKey.wasPressedThisFrame) Cursor.lockState = CursorLockMode.None;
        Cursor.visible = Cursor.lockState != CursorLockMode.Locked;

        // Turning (yaw) on the player root, so the map marker follows it
        float yaw = 0f;
        if (kb.qKey.isPressed || kb.leftArrowKey.isPressed) yaw -= turnSpeed * Time.deltaTime;
        if (kb.eKey.isPressed || kb.rightArrowKey.isPressed) yaw += turnSpeed * Time.deltaTime;

        if (mouse != null && Cursor.lockState == CursorLockMode.Locked)
        {
            Vector2 delta = mouse.delta.ReadValue() * mouseSensitivity;
            yaw += delta.x;

            // Looking up/down only tilts the camera, not the player
            if (cameraTransform != null)
            {
                pitch = Mathf.Clamp(pitch - delta.y, -80f, 80f);
                cameraTransform.localEulerAngles = new Vector3(pitch, 0f, 0f);
            }
        }

        transform.Rotate(0f, yaw, 0f);

        // Moving (relative to where the player faces)
        Vector3 input = Vector3.zero;
        if (kb.wKey.isPressed) input.z += 1f;
        if (kb.sKey.isPressed) input.z -= 1f;
        if (kb.dKey.isPressed) input.x += 1f;
        if (kb.aKey.isPressed) input.x -= 1f;

        Vector3 move = transform.TransformDirection(input.normalized);
        move.y = 0f;
        move *= moveSpeed;

        // Simple gravity, so you step down into the pool and stay on the floor
        if (controller.isGrounded && verticalVelocity < 0f) verticalVelocity = -2f;
        verticalVelocity += Physics.gravity.y * Time.deltaTime;
        move.y = verticalVelocity;

        // Move through physics so colliders block us
        controller.Move(move * Time.deltaTime);
    }
}