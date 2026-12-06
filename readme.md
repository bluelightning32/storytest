# Unit test library for Vintage Story

This library is used to initialize Vintage Story inside unit tests. To improve
the unit test run time, only parts of Vintage Story are initialized. The limit
server supports:

* Loading item and block json files. To speed up server boot time, only the
  json files in the caller specified allowlist are loaded.

For creating new unit tests, link against the library the src directory. The
test directory contains tests for the unit test library itself.

You can look at the test directory for examples of how to use the framework.
However, it does not show an example of building a mod and loading the mod in
the test server. The [Gourmand](https://github.com/bluelightning32/vs-gourmand)
mod is a better example of how to use the test framework. Look in its test
directory.
