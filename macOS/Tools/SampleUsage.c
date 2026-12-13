// macOS only. Read counters for a LAN host and (optionally) its manager.
// clang -O2 -Wall -Wextra -Werror SampleUsage.c -o /tmp/valley-sample
#include <errno.h>
#include <libproc.h>
#include <mach/mach_time.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/resource.h>
#include <time.h>
#include <unistd.h>

typedef struct rusage_info_v0 Usage;

static int positive(const char *text) {
    char *end;
    long n = strtol(text, &end, 10);
    if (!*text || *end || n < 1 || n > INT32_MAX) {
        fprintf(stderr, "Expected a positive integer.\n");
        exit(2);
    }
    return (int)n;
}

static Usage sample(int pid, const char *name, int parent) {
    struct proc_bsdinfo info;
    Usage value;
    if (proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &info, sizeof(info)) != sizeof(info) ||
        strcmp(info.pbi_name, name) || (parent && info.pbi_ppid != (uint32_t)parent) ||
        proc_pid_rusage(pid, RUSAGE_INFO_V0, (rusage_info_t *)&value) != 0 ||
        value.ri_proc_exit_abstime) {
        fprintf(stderr, "Expected a live %s process with the specified parent.\n", name);
        exit(1);
    }
    return value;
}

static double now(void) {
    return clock_gettime_nsec_np(CLOCK_MONOTONIC_RAW) / 1e9;
}

int main(int argc, char **argv) {
    if (argc != 3 && argc != 4) {
        fprintf(stderr, "Usage: %s seconds server_pid [manager_pid]\n", argv[0]);
        return 2;
    }
    int seconds = positive(argv[1]), server = positive(argv[2]);
    int manager = argc == 4 ? positive(argv[3]) : 0;
    mach_timebase_info_data_t tb;
    if (mach_timebase_info(&tb) != KERN_SUCCESS) return 1;
    double scale = (double)tb.numer / tb.denom / 1e9;
    Usage first[2] = {0};
    puts("elapsed_s,host_cpu_s,host_footprint_bytes,host_rss_bytes,manager_cpu_s,manager_footprint_bytes,manager_rss_bytes");
    double start = now();
    for (int i = 0; i <= seconds; i++) {
        double delay = start + i - now();
        if (delay > 0) {
            struct timespec nap = { (time_t)delay, (long)((delay - (time_t)delay) * 1e9) };
            while (nanosleep(&nap, &nap) && errno == EINTR) {}
        }
        double elapsed = now() - start;
        if (elapsed > i + 0.5) {
            fprintf(stderr, "Sampling interrupted. Retry on an awake Mac.\n");
            return 1;
        }
        Usage values[2] = { sample(server, "ValleyServer.Lan", manager), {0} };
        if (manager) values[1] = sample(manager, "ValleyManager", 0);
        printf("%.6f", elapsed);
        for (int j = 0; j < 2; j++) {
            Usage v = values[j];
            if (!i) first[j] = v;
            if (v.ri_proc_start_abstime != first[j].ri_proc_start_abstime) return 1;
            double cpu = (v.ri_user_time - first[j].ri_user_time +
                          v.ri_system_time - first[j].ri_system_time) * scale;
            printf(",%.9f,%llu,%llu", cpu, (unsigned long long)v.ri_phys_footprint,
                   (unsigned long long)v.ri_resident_size);
        }
        puts("");
        fflush(stdout);
    }
    return 0;
}
