using System.Collections;
using UnityEngine;

public class DrinkSpawner : MonoBehaviour
{
    [SerializeField] private GameObject drinkPrefab;
    [SerializeField] private float respawnDelay = 5f;

    private GameObject currentDrink;
    private bool isRespawning;

    private void Start()
    {
        SpawnDrink();
    }

    private void Update()
    {
        if (currentDrink == null && !isRespawning)
        {
            StartCoroutine(RespawnRoutine());
        }
    }

    private IEnumerator RespawnRoutine()
    {
        isRespawning = true;
        yield return new WaitForSeconds(respawnDelay);
        SpawnDrink();
        isRespawning = false;
    }

    private void SpawnDrink()
    {
        if (drinkPrefab == null) return;
        currentDrink = Instantiate(drinkPrefab, transform.position, transform.rotation);
    }
}