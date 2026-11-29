// SPDX-License-Identifier: GPL-3.0-only
#define _GNU_SOURCE
#include <arpa/inet.h>
#include <errno.h>
#include <linux/capability.h>
#include <net/if.h>
#include <pcap/pcap.h>
#include <poll.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/syscall.h>
#include <unistd.h>

#define GAME_PORT 13328
#define MAX_ENDPOINTS 32

static int fail(const char *message)
{
    fprintf(stderr, "%s\n", message);
    return 2;
}

static int drop_capabilities(void)
{
    struct __user_cap_header_struct header = { .version = _LINUX_CAPABILITY_VERSION_3 };
    struct __user_cap_data_struct data[2] = {0};
    return syscall(SYS_capset, &header, data);
}

static int capture(pcap_t *device, const char *filter)
{
    if (pcap_activate(device) < 0) {
        fprintf(stderr, "%s\n", pcap_geterr(device));
        return fail("Install the dedicated helper with cap_net_raw=ep and check the interface name.");
    }

    // The capture socket is open. No capabilities are needed for filter setup or packet forwarding.
    if (drop_capabilities() < 0)
        return fail("Could not drop capture capabilities.");

    struct bpf_program program;
    if (pcap_compile(device, &program, filter, 1, PCAP_NETMASK_UNKNOWN) < 0)
        return fail(pcap_geterr(device));
    int rc = pcap_setfilter(device, &program);
    pcap_freecode(&program);
    if (rc < 0)
        return fail(pcap_geterr(device));

    char error[PCAP_ERRBUF_SIZE];
    int fd = pcap_get_selectable_fd(device);
    if (fd < 0 || pcap_setnonblock(device, 1, error) < 0)
        return fail("This interface does not support interruptible capture.");

    pcap_dumper_t *output = pcap_dump_fopen(device, stdout);
    if (!output)
        return fail(pcap_geterr(device));
    struct pollfd events[] = {{ STDIN_FILENO, POLLIN, 0 }, { fd, POLLIN, 0 }};
    rc = 0;
    while (pcap_dump_flush(output) == 0) {
        int ready = poll(events, 2, -1);
        if (ready < 0 && errno == EINTR)
            continue;
        if (ready < 0 || events[0].revents)
            break;
        if ((events[1].revents & (POLLERR | POLLHUP | POLLNVAL)) ||
            pcap_dispatch(device, 128, pcap_dump, (unsigned char *)output) < 0) {
            rc = fail(pcap_geterr(device));
            break;
        }
    }
    pcap_dump_close(output);
    return rc;
}

int main(int argc, char **argv)
{
    if (argc < 2 || (argc - 2) % 2 || (argc - 2) / 2 > MAX_ENDPOINTS)
        return fail("Usage: cuberadar-capture INTERFACE [ADDRESS PORT ...]");
    if (strcmp(argv[1], "any") != 0 && if_nametoindex(argv[1]) == 0)
        return fail("Capture interface was not found in the helper's network namespace.");

    char filter[4096];
    size_t length = (size_t)snprintf(filter, sizeof(filter), "tcp and (port %d", GAME_PORT);
    for (int i = 2; i < argc; i += 2) {
        unsigned char address[16];
        if (inet_pton(AF_INET, argv[i], address) != 1 && inet_pton(AF_INET6, argv[i], address) != 1)
            return fail("Capture endpoints must use numeric IP addresses.");
        char *end;
        long port = strtol(argv[i + 1], &end, 10);
        if (end == argv[i + 1] || *end || port < 1 || port > 65535 || port == 80 || port == 443)
            return fail("Invalid capture endpoint port.");
        length += (size_t)snprintf(filter + length, sizeof(filter) - length, " or (host %s and port %ld)", argv[i], port);
    }
    snprintf(filter + length, sizeof(filter) - length, ")");

    char error[PCAP_ERRBUF_SIZE];
    pcap_t *device = pcap_create(argv[1], error);
    if (!device)
        return fail(error);
    int rc;
    if ((rc = pcap_set_snaplen(device, 262144)) != 0 ||
        (rc = pcap_set_timeout(device, 100)) != 0 ||
        (rc = pcap_set_buffer_size(device, 16 * 1024 * 1024)) != 0) {
        fprintf(stderr, "Could not configure capture interface %s: %s\n", argv[1], pcap_statustostr(rc));
        pcap_close(device);
        return 2;
    }
    rc = capture(device, filter);
    pcap_close(device);
    return rc;
}
