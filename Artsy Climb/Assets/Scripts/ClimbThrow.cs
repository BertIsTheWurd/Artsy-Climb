using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Climbing;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Gravity;

public class ClimbThrow : MonoBehaviour
{
    public ClimbProvider climbProvider;
    public GravityProvider gravityProvider;
    
    private LocomotionState prevState, currState;
    
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        Debug.Log("Wowie");
    }

    // Update is called once per frame
    void Update()
    {
        UpdateThrowVector();
        
        prevState = currState;
        currState = climbProvider.locomotionState;

        //Start Move
        if (prevState ==  LocomotionState.Idle &&  currState == LocomotionState.Preparing)
        {
            Debug.Log("Started Climb!");
        }

        //End Move
        if (prevState ==  LocomotionState.Moving &&  currState == LocomotionState.Ended)
        {
            Debug.Log("Ended Climb!");
            OnGrabEnd();
        }
    }

    void UpdateThrowVector()
    {
        
    }
    
    void OnGrabEnd()
    {
        
    }
}
