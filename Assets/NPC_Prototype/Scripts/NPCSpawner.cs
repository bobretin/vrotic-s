using System.Collections;
using UnityEngine;

public class NPCSpawner : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private NPCCustomer npcPrefab;
    [SerializeField] private ServeZone serveZone;

    [Header("Settings")]
    [SerializeField] private float respawnDelay = 5f;
    [SerializeField] private Sprite[] orderSprites;

    private int currentSpriteIndex = 0;

    private void Start()
    {
        SpawnNPC();
    }

    private void SpawnNPC()
    {
        if (npcPrefab == null) return;

        NPCCustomer newNPC = Instantiate(npcPrefab, transform.position, transform.rotation);

        if (orderSprites != null && orderSprites.Length > 0)
        {
            newNPC.SetOrderSprite(orderSprites[currentSpriteIndex]);
            currentSpriteIndex = (currentSpriteIndex + 1) % orderSprites.Length;
        }

        if (serveZone != null)
            serveZone.SetCurrentNPC(newNPC);

        newNPC.OnDisappeared += HandleNPCDisappeared;
    }

    private void HandleNPCDisappeared()
    {
        StartCoroutine(RespawnAfterDelay());
    }

    private IEnumerator RespawnAfterDelay()
    {
        yield return new WaitForSeconds(respawnDelay);
        SpawnNPC();
    }
}