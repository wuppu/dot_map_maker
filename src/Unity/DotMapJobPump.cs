using UnityEngine;

// Keeps a background map build (DotMapUnity.GenerateAsync) going whoever started it: each frame it hands the worker
// the pictures it waits for and finishes the job. If it goes away first (Play mode ends, scene unloads) the job is
// cancelled, so the worker never waits for a main thread that is gone.
public class DotMapJobPump : MonoBehaviour
{
    public DotMapUnity.Job job;
    void Update()
    {
        if (job == null || job.Update()) { job = null; Destroy(gameObject); }
    }
    void OnDestroy() { if (job != null && !job.Finished) job.Cancel(); }
}
