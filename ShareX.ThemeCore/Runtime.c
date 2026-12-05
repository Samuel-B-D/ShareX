/* The one piece of data the AOT compiler's code reads: the flag a loop's garbage collection poll checks. A theme DLL
   has no runtime and no garbage collector, so it stays 0 and the poll never calls out (CoreLib.cs: RhpGcPoll). */
int RhpTrapThreads = 0;
