"""Send one request to a registered Windows service on a local message-mode pipe."""

import _winapi as pipe
import ctypes as c
from ctypes import wintypes as w
from time import monotonic


IO_TIMEOUT = 15


def verify_server(handle, service_name):
    kernel = c.WinDLL("kernel32", use_last_error=True)
    advapi = c.WinDLL("advapi32", use_last_error=True)
    get_pid = kernel.GetNamedPipeServerProcessId
    get_pid.argtypes = (w.HANDLE, c.POINTER(w.DWORD))
    get_pid.restype = w.BOOL
    open_manager = advapi.OpenSCManagerW
    open_manager.argtypes = (w.LPCWSTR, w.LPCWSTR, w.DWORD)
    open_manager.restype = w.HANDLE
    open_service = advapi.OpenServiceW
    open_service.argtypes = (w.HANDLE, w.LPCWSTR, w.DWORD)
    open_service.restype = w.HANDLE
    query = advapi.QueryServiceStatusEx
    query.argtypes = (w.HANDLE, c.c_int, c.c_void_p, w.DWORD, c.POINTER(w.DWORD))
    query.restype = w.BOOL
    close = advapi.CloseServiceHandle
    close.argtypes = (w.HANDLE,)
    close.restype = w.BOOL

    server_pid = w.DWORD()
    if not get_pid(handle, c.byref(server_pid)):
        raise c.WinError(c.get_last_error())
    manager = open_manager(None, None, 1)  # SC_MANAGER_CONNECT
    if not manager:
        raise c.WinError(c.get_last_error())
    try:
        service = open_service(manager, service_name, 4)  # SERVICE_QUERY_STATUS
        if not service:
            raise c.WinError(c.get_last_error())
        try:
            status = (w.DWORD * 9)()  # SERVICE_STATUS_PROCESS
            needed = w.DWORD()
            if not query(service, 0, status, c.sizeof(status), c.byref(needed)):
                raise c.WinError(c.get_last_error())
            if status[1] != 4 or status[7] != server_pid.value:  # SERVICE_RUNNING and dwProcessId
                raise PermissionError(f"The pipe is not owned by the running {service_name} service.")
        finally:
            close(service)
    finally:
        close(manager)


def finish(operation, error, deadline):
    if error == pipe.ERROR_IO_PENDING:
        remaining = max(0, int((deadline - monotonic()) * 1000))
        if pipe.WaitForSingleObject(operation.event, remaining) == pipe.WAIT_TIMEOUT:
            operation.cancel()
            operation.GetOverlappedResult(True)
            raise TimeoutError("The service pipe timed out.")
    transferred, error = operation.GetOverlappedResult(True)
    if error:
        raise c.WinError(error)
    return transferred


def exchange(name, service_name, request, max_reply):
    path = rf"\\.\pipe\{name}"
    # Match the desktop's pipe rights and identification-only security context.
    access = 0x00100183
    flags = pipe.FILE_FLAG_OVERLAPPED | 0x00110000  # SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION
    try:
        handle = pipe.CreateFile(path, access, 0, 0, pipe.OPEN_EXISTING, flags, 0)
    except OSError as exc:
        if exc.winerror != pipe.ERROR_PIPE_BUSY:
            raise
        pipe.WaitNamedPipe(path, 2000)
        handle = pipe.CreateFile(path, access, 0, 0, pipe.OPEN_EXISTING, flags, 0)

    try:
        verify_server(handle, service_name)
        pipe.SetNamedPipeHandleState(handle, pipe.PIPE_READMODE_MESSAGE, None, None)
        deadline = monotonic() + IO_TIMEOUT
        write, error = pipe.WriteFile(handle, request, overlapped=True)
        if finish(write, error, deadline) != len(request):
            raise OSError("The service pipe received an incomplete request.")
        read, error = pipe.ReadFile(handle, max_reply, overlapped=True)
        finish(read, error, deadline)
        return read.getbuffer()
    finally:
        pipe.CloseHandle(handle)
