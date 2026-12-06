# Tracked archive topics

Use **Viewer → Configuration → Archive assistant → Tracked topics** while signed in as the owner. Choose **Track topic**, name the topic, and select its named data sources. Copy the topic ID when you want to resume the topic in a new assistant conversation. Name each source the assistant should use for that answer. [Archive assistant setup](archive-assistant.md) · [Implementation issue](https://github.com/SapkaLabs/TeleVault/issues/259)

## Resume and record an answer

1. Ask the assistant to use `archive_sources` to find the chosen IDs and call `archive_topic_resume` with the topic ID and each `sourceId`. Each source returns its saved claims and the observations added since its last confirmed answer. If the tool returns `next`, pass it as `cursor` until it returns a `checkpoint`.
2. Ask for a fresh lookup when `needsFreshLookup` is true. Compare authorized claims and cite the supporting observations. Identify any unavailable source, membership change or gap that limits the answer.
3. After receiving the answer, paste its recording JSON into that topic's **Delivered answer JSON** field. Check the claims and attributions against the answer, then choose **Record delivered answer**. Use one checkpoint and claims array per covered source. An empty claims array records a covered source with no supported finding. If a source was unavailable, omit it to keep its earlier comparison point.

The following JSON uses synthetic message IDs and a placeholder for the checkpoint. Use the actual checkpoint from the completed tool response. The four IDs come from that source's search, history, or topic observations. Include the exact `mediaRevision` ID as a quoted string when the claim relies on an attachment.

```json
{
  "sources": [
    {
      "checkpoint": "<completed source checkpoint>",
      "claims": [
        {
          "text": "The workshop moved to South Hall.",
          "evidence": [
            { "account": "1", "chat": "9", "message": "17", "observation": "44" }
          ]
        }
      ]
    }
  ]
}
```

The Viewer accepts up to eight sources, six claims per source, 320 characters per claim, and five references per claim. Each saved claim must be independently supported by its source. Copy the checkpoint and source references exactly. If a cited observation arrived after the scan's boundary, resume again before recording it.

## Comparison behavior

An archive observation's committed position determines whether it is new. An edit to an old message and an older message captured by backfill can both follow the saved position. The tool returns the capture time, source provenance and whether the message already had an observation. Initial resumes and resumes after a scope change page through the retained authorized observations. Other resumes page from the preceding delivered position. Each scan stops at the boundary established by its first page. Later arrivals remain available for the next comparison.

Topic recalls recheck the current named grant and each supporting message observation or available attachment revision. If any support for a claim is unavailable, the entire claim is withheld and the response flags incomplete prior evidence. A changed grant calls for a fresh lookup because a newly allowed chat may have observations from before the saved position. A known account capture gap and unverified archive completeness have separate coverage values. Citations open the message in the Viewer under the signed-in reader's current permissions. The observation ID identifies the version in its captured history. [Archive read grant decision](https://github.com/SapkaLabs/TeleVault/issues/251)

The saved answer, source positions and selected sources survive a worker restart. Prepared checkpoints expire on restart or token replacement and become stale if source membership or the delivered comparison point changes. Resume again when a checkpoint expires. Preparing, paging or abandoning an answer leaves the comparison point intact. The worker records only the sources in a successful owner confirmation, in a single archive transaction. An exact retry of a recent stored confirmation returns the same success, including after restart. Account archive erasure removes saved claims that cite the erased account. To delete the topic and its recorded answer, choose **Forget topic → Delete comparison record**. The ordinary conversation transcript stays with the assistant client. [Topic memory decision](https://github.com/SapkaLabs/TeleVault/issues/253)
