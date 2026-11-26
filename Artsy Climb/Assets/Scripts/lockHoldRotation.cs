using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Climbing;

public class HandHoldLock : MonoBehaviour
{
    [SerializeField] NearFarInteractor interactor;
    [SerializeField] Transform handModel;   // the child model, NOT the interactor

    Quaternion lockedRot;
    Quaternion originalLocalRot;
    bool locked;

    void OnEnable()
    {
        interactor.selectEntered.AddListener(OnGrab);
        interactor.selectExited.AddListener(OnRelease);
        Application.onBeforeRender += ApplyLock;
    }

    void OnDisable()
    {
        interactor.selectEntered.RemoveListener(OnGrab);
        interactor.selectExited.RemoveListener(OnRelease);
        Application.onBeforeRender -= ApplyLock;

        if (locked)
        {
            locked = false;
            handModel.localRotation = originalLocalRot;
        }
    }

    void OnGrab(SelectEnterEventArgs args)
    {
        if (args.interactableObject is not ClimbInteractable) return;
        originalLocalRot = handModel.localRotation;
        lockedRot = handModel.rotation;
        locked = true;
    }

    void OnRelease(SelectExitEventArgs args)
    {
        if (!locked) return;
        locked = false;
        handModel.localRotation = originalLocalRot;
    }

    void LateUpdate() => ApplyLock();

    void ApplyLock()
    {
        if (locked)
            handModel.rotation = lockedRot;
    }
}