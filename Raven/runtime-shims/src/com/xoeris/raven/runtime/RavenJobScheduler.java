package com.xoeris.raven.runtime;

import android.app.job.JobInfo;
import android.app.job.JobScheduler;
import android.app.job.JobWorkItem;
import java.util.ArrayList;
import java.util.List;

/** There is no system process to run jobs later, so scheduling reports failure; WorkManager still runs work in-process. */
public class RavenJobScheduler extends JobScheduler {
    @Override public int schedule(JobInfo job) { return RESULT_FAILURE; }
    @Override public int enqueue(JobInfo job, JobWorkItem work) { return RESULT_FAILURE; }
    @Override public void cancel(int jobId) {}
    @Override public void cancelAll() {}
    @Override public List<JobInfo> getAllPendingJobs() { return new ArrayList<>(); }
    @Override public JobInfo getPendingJob(int jobId) { return null; }
}
