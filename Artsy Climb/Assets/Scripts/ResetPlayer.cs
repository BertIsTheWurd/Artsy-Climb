using UnityEngine;

public class ResetPlayer : MonoBehaviour
{

    public GameObject player;

    // Update is called once per frame
    void Update()
    {
        if (player.transform.position.y < -5)
        {
            player.transform.position = new  Vector3(0f, 5f, 0f);
        }
    }
}
