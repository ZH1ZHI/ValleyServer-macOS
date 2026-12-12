#include <dlfcn.h>
#include <stdio.h>

// Load the macOS game's own x64 runtime only in this external test process.
int main(int argc, char **argv) {
    if (argc < 3 || argc > 5) return 2;
    void *library = dlopen(argv[1], RTLD_NOW);
    if (!library) { fprintf(stderr, "%s\n", dlerror()); return 1; }
    int (*run)(int, char **) = dlsym(library, "hostfxr_main");
    if (!run) { fprintf(stderr, "%s\n", dlerror()); return 1; }
    return run(argc - 1, argv + 1);
}
